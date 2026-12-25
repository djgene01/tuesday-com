using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Tuesday.Domain.Workspaces;

namespace Tuesday.Web;

// Provider hosts are fixed. The portal accepts app credentials, never a token or discovery URL.
public sealed class ChannelOAuth(HttpClient http)
{
    public sealed record Choice(string Label, ConnectionValues Grant);
    public const string Reports = "GoogleReports";
    public const string AnalyticsScope = "https://www.googleapis.com/auth/analytics.readonly";
    public const string SearchScope = "https://www.googleapis.com/auth/webmasters.readonly";
    private const string GmailSend = "https://www.googleapis.com/auth/gmail.send";
    private const string Microsoft = "https://login.microsoftonline.com/common/oauth2/v2.0/";
    private const string LinkedIn = "https://www.linkedin.com/oauth/v2/";
    public static bool Supports(string p) => p is Reports or "Gmail" or "Outlook" or "Facebook" or "Instagram" or "WhatsApp" or "LinkedIn";
    public static bool Meta(string p) => p is "Facebook" or "Instagram" or "WhatsApp";
    public static string Name(string p) => p switch
    {
        Reports or "Gmail" => "Google", "Outlook" => "Microsoft", "LinkedIn" => "LinkedIn", _ => "Facebook"
    };
    public static string Scopes(string p, bool organisation = false, bool insights = false) => p switch
    {
        Reports => $"openid email {AnalyticsScope} {SearchScope}",
        "Gmail" => $"openid email {GmailSend}",
        "Outlook" => "offline_access User.Read Mail.Send",
        "LinkedIn" => organisation ? "openid profile w_organization_social" + (insights ? " rw_organization_admin" : "") : "openid profile w_member_social",
        "Facebook" => "pages_show_list,pages_read_engagement,pages_manage_posts" + (insights ? ",read_insights" : ""),
        "Instagram" => "pages_show_list,pages_read_engagement,instagram_basic,instagram_content_publish" + (insights ? ",instagram_manage_insights" : ""),
        "WhatsApp" => "whatsapp_business_management,whatsapp_business_messaging",
        _ => throw new ArgumentException(nameof(p))
    };
    public static string? Validate(string p, ConnectionValues app)
    {
        static bool Numeric(string s) => Regex.IsMatch(s, @"\A[0-9]{3,30}\z");
        if (!Supports(p) || app.Locked || !Regex.IsMatch(app.ClientId, @"\A[A-Za-z0-9._-]{1,512}\z")
            || app.ClientSecret.Length is 0 or > 4096 || app.ClientSecret.Any(c => c < '!' || c > '~'))
            return "Enter the app’s client ID and secret from the provider console.";
        if (Meta(p))
        {
            if (!Numeric(app.ClientId) || !Regex.IsMatch(app.Version, @"\Av[0-9]{1,3}\.0\z"))
                return "Use the numeric Meta app ID and its supported Graph API version, for example v25.0.";
            if (app.LoginConfig != "" && !Numeric(app.LoginConfig)) return "Check the numeric Login for Business configuration ID.";
            if (p == "WhatsApp" && !Numeric(app.BusinessId)) return "Enter your WhatsApp Business account ID.";
        }
        if (p == "LinkedIn" && app.BusinessId != "" && !Numeric(app.BusinessId))
            return "Use the numeric LinkedIn organisation ID or leave it blank for a personal profile.";
        if (p == "LinkedIn" && !LinkedInApi.Usable(app.Version)) return LinkedInApi.Advice;
        return null;
    }

    public static string Authorize(string p, ConnectionValues app, string redirect, string state, string verifier)
    {
        if (Validate(p, app) != null) throw new InvalidOperationException();
        var endpoint = p switch
        {
            Reports or "Gmail" => "https://accounts.google.com/o/oauth2/v2/auth",
            "Outlook" => Microsoft + "authorize",
            "LinkedIn" => LinkedIn + "authorization",
            _ => $"https://www.facebook.com/{app.Version}/dialog/oauth"
        };
        var q = new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = app.ClientId, ["redirect_uri"] = redirect, ["state"] = state
        };
        if (Meta(p) && app.LoginConfig != "") q["config_id"] = app.LoginConfig;
        else q["scope"] = Scopes(p, app.BusinessId != "", app.Insights);
        if (p is Reports or "Gmail" or "Outlook")
        {
            q["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            q["code_challenge_method"] = "S256";
            q["prompt"] = p is Reports or "Gmail" ? "select_account consent" : "select_account";
            if (p is Reports or "Gmail") q["access_type"] = "offline";
        }
        return QueryHelpers.AddQueryString(endpoint, q);
    }

    private async Task<JsonElement> Fetch(string url, CancellationToken ct, string? bearer = null,
        Dictionary<string, string>? form = null)
    {
        using var request = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (form != null) request.Content = new FormUrlEncodedContent(form);
        if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static string Get(JsonElement x, string key) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()! : "";
    private static string Required(JsonElement x, string key) =>
        Get(x, key) is { Length: > 0 and <= 8192 } v && v.All(c => c is >= '!' and <= '~') ? v : throw new JsonException();

    public async Task<List<Choice>> ExchangeAsync(string p, ConnectionValues app, string redirect, string code,
        string verifier, CancellationToken ct)
    {
        if (Validate(p, app) != null) throw new InvalidOperationException();
        string graph = $"https://graph.facebook.com/{app.Version}";
        var endpoint = p switch
        {
            Reports or "Gmail" => "https://oauth2.googleapis.com/token",
            "Outlook" => Microsoft + "token",
            "LinkedIn" => LinkedIn + "accessToken",
            _ => graph + "/oauth/access_token"
        };
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret,
            ["redirect_uri"] = redirect, ["code"] = code, ["grant_type"] = "authorization_code"
        };
        if (p is Reports or "Gmail" or "Outlook") fields["code_verifier"] = verifier;
        // Meta documents a server-only GET for these two exchanges. This dedicated
        // client has logging, cookies and automatic redirects disabled.
        async Task<JsonElement> MetaExchange(Dictionary<string, string> query) =>
            await Fetch(QueryHelpers.AddQueryString(endpoint, query.Select(x =>
                new KeyValuePair<string, string?>(x.Key, x.Value))), ct);
        JsonElement response;
        if (Meta(p))
        {
            fields.Remove("grant_type");
            response = await MetaExchange(fields);
            if (response.TryGetProperty("expires_in", out var duration) &&
                duration.TryGetInt32(out var lifetime) && lifetime is > 0 and < 86400)
            {
                response = await MetaExchange(new()
                {
                    ["grant_type"] = "fb_exchange_token", ["fb_exchange_token"] = Required(response, "access_token"),
                    ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret
                });
            }
        }
        else response = await Fetch(endpoint, ct, form: fields);
        var token = Required(response, "access_token");
        if (p == Reports)
        {
            var scopes = Get(response,"scope").Split(' ');
            if (!scopes.Contains(AnalyticsScope) && !scopes.Contains(SearchScope))
                throw new InvalidOperationException("Missing reporting access.");
            var identity = await Fetch("https://openidconnect.googleapis.com/v1/userinfo",ct,token);
            var email = Get(identity,"email");
            if (!ChannelGateway.Email(email) || !identity.GetProperty("email_verified").GetBoolean())
                throw new InvalidOperationException("Unverified Google account.");
            return [new(email,new() { Account = email, ClientId = app.ClientId, Owner = Required(identity,"sub"),
                RefreshToken = Required(response,"refresh_token"), SignedIn = true })];
        }
        if (p is "Gmail" or "Outlook")
        {
            var google = p == "Gmail";
            var scopes = Get(response, "scope").Split(' ');
            if (!(google ? scopes.Contains(GmailSend) : scopes.Any(scope =>
                scope.Equals("Mail.Send", StringComparison.OrdinalIgnoreCase) ||
                scope.Equals("https://graph.microsoft.com/Mail.Send", StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("permission");
            var profile = await Fetch(google ? "https://openidconnect.googleapis.com/v1/userinfo"
                : "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName", ct, token);
            if (google && (!profile.TryGetProperty("email_verified", out var verified) || verified.ValueKind != JsonValueKind.True))
                throw new JsonException();
            var email = Get(profile, google ? "email" : "mail");
            if (!google && email == "") email = Get(profile, "userPrincipalName");
            if (!ChannelGateway.Email(email)) throw new JsonException();
            return [new(email, new() { Account = email, RefreshToken = Required(response, "refresh_token"),
                ClientId = app.ClientId, ClientSecret = app.ClientSecret })];
        }
        DateTimeOffset? expiry = response.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var ttl)
            && ttl > 0 ? DateTimeOffset.UtcNow.AddSeconds(ttl) : null;
        if (p == "LinkedIn")
        {
            bool organisation = app.BusinessId != "";
            if (Get(response, "scope") is { Length: > 0 } granted &&
                !granted.Split(' ', ',').Contains(organisation ? "w_organization_social" : "w_member_social")) throw new InvalidOperationException("permission");
            var profile = await Fetch("https://api.linkedin.com/v2/userinfo", ct, token);
            var member = Required(profile, "sub");
            var id = organisation ? "urn:li:organization:" + app.BusinessId : "urn:li:person:" + member;
            return [new(Get(profile, "name") + " · " + id, new() { Account = id, Token = token, Version = app.Version, Expires = expiry })];
        }

        // Follow only the opaque cursor, never a URL or host supplied by a provider response.
        var path = p switch
        {
            "WhatsApp" => $"/{app.BusinessId}/phone_numbers?fields=id,display_phone_number,verified_name",
            "Instagram" => "/me/accounts?fields=name,instagram_business_account{id,username}",
            _ => "/me/accounts?fields=id,name,access_token"
        };
        var url = graph + path + "&limit=50";
        var choices = new List<Choice>();
        string cursor = "";
        for (int page = 0; page < 5 && choices.Count < 100; page++)
        {
            var list = await Fetch(cursor == "" ? url : QueryHelpers.AddQueryString(url, "after", cursor), ct, token);
            foreach (var row in list.GetProperty("data").EnumerateArray())
            {
                var account = Get(row, "id");
                var label = Get(row, "name");
                var credential = token;
                if (p == "Instagram")
                {
                    if (!row.TryGetProperty("instagram_business_account", out var ig)) continue;
                    account = Get(ig, "id");
                    label = "@" + Get(ig, "username") + " · " + label;
                }
                else if (p == "WhatsApp") label = Get(row, "verified_name") + " " + Get(row, "display_phone_number");
                else credential = Get(row, "access_token");
                if (credential.Length is 0 or > 8192 || !Regex.IsMatch(account, @"\A[0-9]{3,30}\z")) continue;
                choices.Add(new($"{label} · {account}", new() { Account = account, Token = credential,
                    Version = app.Version, Expires = expiry }));
            }
            if (!list.TryGetProperty("paging", out var paging) || Get(paging, "next") == ""
                || !paging.TryGetProperty("cursors", out var cursors) || (cursor = Get(cursors, "after")) == "") break;
        }
        return choices;
    }
}
