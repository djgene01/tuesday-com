using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;

namespace Tuesday.Web;

public sealed record ProbeResult(string Name, string State, string Detail, DateTimeOffset Checked,
    DateTimeOffset? NextCheck = null)
{
    // Older checks have no retry metadata. Confirm an unresolved failure once after upgrade.
    public bool Due(DateTimeOffset now) =>
        (NextCheck ?? (State == "Failed" ? Checked.AddMinutes(2) : Checked.AddHours(6))) <= now;
}

// Use only provider identity endpoints and existing OAuth exchanges. Never call delivery or model endpoints.
// Results are retained and may be shown to agents, so keep all account and response data out of the text.
public sealed class OperationsChecks(HttpClient http, ITenantContext tenant, ConnectionStore store,
    AnalyticsReader reader, HermesExperts hermes)
{
    public async Task<ProbeResult> Check(string name, CancellationToken ct, bool allowRefresh = true)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin || tenant.UserId == null)
            throw new UnauthorizedAccessException();
        if (name is not ("Hermes" or "Google reporting") && !Enum.GetNames<Channel>().Contains(name))
            throw new ArgumentException("Unsupported integration.", nameof(name));

        ProbeResult Result(string state, string detail, bool transient = false)
        {
            var now = DateTimeOffset.UtcNow;
            return new(name, state, detail, now, transient ? now.AddMinutes(2) : now.AddHours(6));
        }
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var checkingDeliveryIdentity = false;
        try
        {
            if (name == "Hermes")
            {
                if (!hermes.Ready) return Result("Skipped", "Check Hermes activation and settings.");
                if (!await hermes.ToolsDisabledAsync(token))
                    return Result("Failed", "Check the gateway policy. The dedicated profile must have all tools disabled.");
                if (hermes.Managed)
                {
                    var catalog = await hermes.CatalogAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (catalog == null) return Result("Failed", "Could not read the Hermes model catalogue.");
                    if (!catalog.Connected && !catalog.CodexConnected)
                        return Result("Failed", "The gateway responded. Connect a model provider.");
                }
                return Result("Verified", "Gateway and tool policy verified. No model was invoked.");
            }

            const string googleIdentity = "https://openidconnect.googleapis.com/v1/userinfo";
            if (name == "Google reporting")
            {
                var grant = store.ReportsGrant();
                if (grant.Locked) return Result("Failed", "Restore access to the saved Google credentials.");
                if (!grant.SignedIn) return Result("Skipped", "Connect Google reporting first.");
                var access = await reader.ReportsToken(store, grant.Owner, token);
                var identity = await Get(googleIdentity, access, token);
                return Field(identity, "sub") == grant.Owner && VerifiedEmail(identity, grant.Account)
                    ? Result("Verified", "Google sign-in verified. Check Analytics and Search Console property access separately.")
                    : Result("Failed", "Google did not confirm the linked account. Reconnect reporting.");
            }

            var channel = Enum.Parse<Channel>(name);
            var credentials = store.Read(name);
            var connection = ChannelGateway.Describe(channel, credentials);
            if (credentials.Locked) return Result("Failed", "Restore access to the saved credentials.");
            if (credentials.Expires <= DateTimeOffset.UtcNow) return Result("Failed", "Credentials expired. Reconnect this account.");
            if (!connection.Configured)
                return credentials.HasCredential || credentials.Enabled
                    ? Result("Failed", "Check the account and provider settings.")
                    : Result("Skipped", "Connect an account before checking it.");

            // A manual mail check can rotate a refresh token, like an ordinary provider sign-in.
            // Background polls never use this exchange. They can still check a stored access token.
            if (!allowRefresh && string.IsNullOrWhiteSpace(credentials.Token))
                return Result("Skipped", "Run a manual check to refresh the mail access token.");
            var bearer = await ChannelGateway.TokenAsync(http, store, channel, credentials, token);
            var graph = $"https://graph.facebook.com/{credentials.Version}";
            var url = channel switch
            {
                Channel.Gmail => googleIdentity,
                Channel.Outlook => "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName",
                Channel.LinkedIn => "https://api.linkedin.com/v2/userinfo",
                Channel.Facebook => graph + "/me?fields=id,category",
                Channel.Instagram or Channel.WhatsApp => $"{graph}/{connection.Account}?fields=id",
                _ => throw new InvalidOperationException()
            };
            checkingDeliveryIdentity = true;
            JsonElement profile;
            try { profile = await Get(url, bearer, token); }
            catch (HttpRequestException ex) when (channel == Channel.Facebook && (int?)ex.StatusCode >= 500)
            {
                // A Page category lookup can fail independently. A reduced identity response is partial evidence.
                profile = await Get(graph + "/me?fields=id", bearer, token);
                if (Field(profile, "id") == connection.Account)
                    return Result("Limited", $"Page ID verified. Facebook returned HTTP {(int)ex.StatusCode.Value} for category details. Posting rights untested.");
                return Result("Failed", "Facebook did not confirm the selected Page ID. Check the connection.");
            }
            var account = connection.Account;
            if (channel == Channel.LinkedIn && account.StartsWith("urn:li:organization:", StringComparison.Ordinal)
                && Field(profile, "sub").Length > 0)
                return Result("Limited", "Member sign-in verified. Organisation access and publishing permissions remain untested.");
            var matches = channel switch
            {
                Channel.Gmail => VerifiedEmail(profile, account),
                Channel.Outlook => account.Equals(Field(profile, "mail"), StringComparison.OrdinalIgnoreCase)
                    || account.Equals(Field(profile, "userPrincipalName"), StringComparison.OrdinalIgnoreCase),
                Channel.LinkedIn => account == "urn:li:person:" + Field(profile, "sub"),
                Channel.Facebook => Field(profile, "id") == account && !string.IsNullOrWhiteSpace(Field(profile, "category")),
                _ => Field(profile, "id") == account
            };
            return matches ? Result("Verified", "Account identity verified. Sending permission remains untested.")
                : Result("Failed", "The provider did not confirm the selected account. Check the connection.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result("Failed", "The provider check timed out. Try later.", true);
        }
        catch (HttpRequestException ex)
        {
            return ex.StatusCode switch
            {
                HttpStatusCode.Forbidden when checkingDeliveryIdentity =>
                    Result("Limited", "Identity access denied. Send-only permissions may not allow this check."),
                HttpStatusCode.Forbidden => Result("Failed", "Provider access denied. Review permissions and reconnect."),
                HttpStatusCode.Unauthorized => Result("Failed", "Credentials rejected. Check sign-in and reconnect."),
                HttpStatusCode.BadRequest => Result("Failed", "Provider rejected the check. Review credentials and API version."),
                HttpStatusCode.TooManyRequests => Result("Failed", "Provider rate limit reached. Try later."),
                null => Result("Failed", $"Network failure ({ex.HttpRequestError}). Check service availability.", true),
                var status => Result("Failed", $"Provider check returned HTTP {(int)status.Value}. Check service availability.",
                    (int)status.Value >= 500 || status == HttpStatusCode.RequestTimeout)
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or ArgumentException)
        {
            return Result("Failed", "Check the provider configuration and reconnect if needed.");
        }
    }

    private async Task<JsonElement> Get(string url, string bearer, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(token);
    }

    private static string Field(JsonElement profile, string field) =>
        profile.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static bool VerifiedEmail(JsonElement profile, string account) =>
        ChannelGateway.Email(account) && account.Equals(Field(profile, "email"), StringComparison.OrdinalIgnoreCase) &&
        profile.TryGetProperty("email_verified", out var flag) && flag.ValueKind == JsonValueKind.True;
}
