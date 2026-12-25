using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public sealed class ConnectionValues
{
    public string Account { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Enabled { get; set; }
    public string Token { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string Key { get; set; } = "";
    public string Owner { get; set; } = "";
    public string Expert { get; set; } = "";
    public int Revision { get; set; }
    public bool Insights { get; set; }
    public bool AgentMayEnable { get; set; }
    public bool SignedIn { get; set; }
    public DateTimeOffset? Expires { get; set; }
    public string BusinessId { get; set; } = "";
    public string LoginConfig { get; set; } = "";
    public bool Locked { get; set; }
    public bool HasCredential => Token.Length > 0 || RefreshToken.Length > 0 || Key.Length > 0;
}

public sealed class ConnectionStore(TuesdayDbContext db, ITenantContext tenant,
    IDataProtectionProvider protection, IConfiguration config)
{
    public static readonly string[] Providers = [.. Enum.GetNames<Channel>(), "Leads", "Hermes", "Webhook"];

    private IDataProtector Protector(Guid id, string provider) =>
        protection.CreateProtector("Tuesday.Connections.v1", id.ToString("N"), provider);

    public ConnectionValues Read(string provider)
    {
        if (!tenant.IsResolved || tenant.Role is not (TenantRole.Admin or TenantRole.Member)
            || !Providers.Contains(provider)) throw new UnauthorizedAccessException();
        return Read(tenant.TenantId!.Value, provider);
    }

    // Web forms arrive before tenant resolution. Only lead authentication uses this path.
    internal ConnectionValues LeadCredentials(Guid tenantId) => Read(tenantId, "Leads");

    private ConnectionValues Read(Guid tenantId, string provider)
    {
        var rows = db.IntegrationSettings.AsNoTracking();
        if (!tenant.IsResolved && provider == "Leads") rows = rows.IgnoreQueryFilters();
        var row = rows.SingleOrDefault(x => x.TenantId == tenantId && x.Provider == provider);
        if (row == null)
        {
            if (provider == "Hermes") return new() { Enabled = true };
            return LinkedInApi.ReadSettings(provider, config.GetSection($"Integrations:Tenants:{tenantId}:{provider}").Get<ConnectionValues>() ?? new());
        }
        try
        {
            var result = JsonSerializer.Deserialize<ConnectionValues>(Protector(tenantId, provider).Unprotect(row.ProtectedData))
                ?? throw new JsonException();
            result.Revision = row.Revision;
            return LinkedInApi.ReadSettings(provider, result);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            // Never re-enable a deployment credential when a saved override cannot be read.
            return new() { Locked = true, Revision = row.Revision };
        }
    }

    public async Task<string?> UpdateAsync(string provider, int revision, IFormCollection form,
        string action, CancellationToken ct)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin || !Providers.Contains(provider))
            return "Administrator access required.";
        var current = Read(provider);
        if (revision != current.Revision) return "Settings changed. Reload before trying again.";
        string Field(string name) => form[name].ToString().Trim();
        if (action is not ("save" or "clear" or "check" or "pause")) return "Unknown action.";
        if (current.Locked && action != "clear") return "Unable to unlock credentials. Restore the key ring or clear these settings.";
        var value = new ConnectionValues { Enabled = Field("enabled") == "yes" };
        if (action == "clear")
        {
            if (provider == "Hermes" || Field("confirmClear") != "yes") return "Confirm disconnection first.";
            value = new();
        }
        else if (action == "pause")
        {
            value = current;
            value.Enabled = false;
            value.AgentMayEnable = false;
        }
        else if (provider != "Hermes")
        {
            var issues = await ValidateAsync(provider, current, value, Field, ct);
            if (issues != null) return issues;
        }
        if (action == "check") return null;
        return await Persist(provider, revision, value, action, ct);
    }

    private string ReportsKey => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid user
        ? $"reports:{user:N}" : throw new UnauthorizedAccessException();

    public ConnectionValues ReportsGrant()
    {
        var key = ReportsKey;
        return Read(tenant.TenantId!.Value,key);
    }

    public Task<string?> DisconnectReports(int revision,CancellationToken ct) => SaveReports(revision,null,ct);

    internal Task<string?> SaveReports(int revision,ConnectionValues? grant,CancellationToken ct) =>
        Persist(ReportsKey,revision,grant ?? new(),grant == null ? "disconnected" : "linked",ct);

    public ConnectionValues OAuthApp(string provider)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin || !ChannelOAuth.Supports(provider))
            throw new UnauthorizedAccessException();
        return Read(tenant.TenantId!.Value, "OAuth." + provider);
    }

    public Task<string?> RegisterAsync(string provider, int revision, ConnectionValues app, CancellationToken ct)
    {
        var current = OAuthApp(provider);
        if (current.Revision != revision || current.Locked)
            return Task.FromResult<string?>("Reload before editing this registration.");
        if (app.ClientId == current.ClientId && app.ClientSecret == "") app.ClientSecret = current.ClientSecret;
        var issue = ChannelOAuth.Validate(provider, app);
        return issue != null ? Task.FromResult<string?>(issue)
            : Persist("OAuth." + provider, revision, app, "registered", ct);
    }

    public Task<string?> RemoveAppAsync(string provider, int revision, CancellationToken ct)
    {
        _ = OAuthApp(provider);
        return Persist("OAuth." + provider, revision, new(), "unregistered", ct);
    }

    public Task<string?> LinkAsync(string provider, int revision, ConnectionValues grant, CancellationToken ct)
    {
        var current = Read(provider);
        if (tenant.Role != TenantRole.Admin || current.Locked || !ChannelOAuth.Supports(provider)
            || !ChannelGateway.Describe(Enum.Parse<Channel>(provider), grant).Configured)
            return Task.FromResult<string?>("This account cannot be linked.");
        grant.Enabled = false;
        grant.SignedIn = true;
        grant.Expert = current.Expert;
        return Persist(provider, revision, grant, "linked", ct);
    }

    internal Task<string?> EnableVerifiedPageAsync(ConnectionValues page, CancellationToken ct)
    {
        if (tenant.Role != TenantRole.Admin || !page.AgentMayEnable || !page.SignedIn || page.Enabled ||
            page.Expires <= DateTimeOffset.UtcNow || !ChannelGateway.Describe(Channel.Facebook, page).Configured)
            throw new InvalidOperationException();
        page.Enabled = true;
        return Persist("Facebook", page.Revision, page, "facebook_enabled_by_mcp", ct);
    }

    internal async Task RotateAsync(Channel channel, ConnectionValues value, string replacement, CancellationToken ct)
    {
        if (tenant.Role != TenantRole.Admin || !value.SignedIn || !ChannelGateway.Mail(channel) ||
            replacement == value.RefreshToken || replacement.Length is 0 or > 8192) return;
        value.RefreshToken = replacement;
        var issue = await Persist(channel.ToString(), value.Revision, value, "refreshed", ct);
        if (issue != null) throw new InvalidOperationException(issue);
    }

    private async Task<string?> Persist(string provider, int revision, ConnectionValues value, string action, CancellationToken ct)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin) return "Administrator access required.";
        var id = tenant.TenantId!.Value;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == provider, ct);
        if ((row?.Revision ?? 0) != revision) return "Settings changed. Reload before trying again.";
        if (row == null)
        {
            row = new() { TenantId = id, Provider = provider, ProtectedData = "" };
            db.IntegrationSettings.Add(row);
        }
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        row.ProtectedData = Protector(id, provider).Protect(JsonSerializer.Serialize(value));
        var audit = AuditEntry.Record(id, tenant.UserId, "integration." + action, "Integration", provider,
            $"revision={row.Revision}, enabled={value.Enabled}");
        db.AuditEntries.Add(audit);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // A concurrent refresh must not poison the subsequent outbox status update.
            db.Entry(row).State = EntityState.Detached;
            db.Entry(audit).State = EntityState.Detached;
            return "Settings could not be saved. Reload to check the latest revision.";
        }
        return null;
    }

    private async Task<string?> ValidateAsync(string provider, ConnectionValues current,
        ConnectionValues value, Func<string,string> field, CancellationToken ct)
    {
        static bool Valid(string secret) => secret.Length is > 0 and <= 8192 && secret.All(c => c is >= '!' and <= '~');
        if (provider is "Leads" or "Webhook")
        {
            if (provider == "Leads")
            {
                if (!Guid.TryParse(field("owner"), out var owner) ||
                    !await db.Memberships.AnyAsync(x => x.UserId == owner && x.Role == TenantRole.Admin, ct))
                    return "Choose a current company administrator.";
                value.Owner = owner.ToString();
            }
            else
            {
                value.Account = field("account");
                if (!Regex.IsMatch(value.Account, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z"))
                    return "Enter a route name using letters, digits, underscores or hyphens.";
            }
            value.Key = field("key");
            if (value.Key == "" && current.Account == value.Account) value.Key = current.Key;
            if (!Valid(value.Key) || value.Key.Length < 32) return "Use a separate secret of at least 32 characters without spaces.";
            return null;
        }

        var channel = Enum.Parse<Channel>(provider);
        value.Account = field("account");
        value.Version = ChannelGateway.Mail(channel) ? "" : field("version");
        if (channel == Channel.LinkedIn && !LinkedInApi.Usable(value.Version)) return LinkedInApi.Advice;
        value.Expert = field("expert");
        if (value.Expert != "" && !HermesExperts.ConversationRoles.Contains(value.Expert)) return "Choose a listed Hermes expert.";
        if (ChannelGateway.Describe(channel, value).Account == "")
            return channel switch
            {
                Channel.Gmail or Channel.Outlook => "Enter the full sending email address, for example sales@example.com.",
                Channel.LinkedIn => "Check the account URN. Use urn:li:organization:123 or a person URN.",
                _ => "Enter a numeric ID of 3 to 30 digits and the Graph version used by your app, for example v25.0."
            };
        var same = current.Account == value.Account;
        if (current.SignedIn && same &&
            (ChannelGateway.Mail(channel) ? field("mode") == "oauth" && field("clientId") == current.ClientId
                && field("clientSecret") == "" && field("refreshToken") == "" : field("token") == ""))
        {
            if (value.Enabled && current.Expires <= DateTimeOffset.UtcNow) return "Sign in again before enabling this connection.";
            value.SignedIn = true;
            value.AgentMayEnable = provider == "Facebook" && field("delegate") == "yes" && (value.Enabled || !current.Enabled);
            value.Expires = current.Expires;
        }
        if (ChannelGateway.Mail(channel) && field("mode") == "oauth")
        {
            value.ClientId = field("clientId");
            value.ClientSecret = field("clientSecret");
            value.RefreshToken = field("refreshToken");
            if (same && current.ClientId == value.ClientId)
            {
                if (value.ClientSecret == "") value.ClientSecret = current.ClientSecret;
                if (value.RefreshToken == "") value.RefreshToken = current.RefreshToken;
            }
            if (!Valid(value.ClientId) || !Valid(value.ClientSecret) || !Valid(value.RefreshToken))
                return "Supply a client ID, client secret and refresh token for this mailbox.";
        }
        else
        {
            value.Token = field("token");
            if (same && value.Token == "") value.Token = current.Token;
            if (value.Token == "" && (value.Enabled || current.HasCredential))
                return "Provide a fresh token for the selected account or credential type.";
            if (value.Token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return "Remove the word Bearer and paste only the provider’s access token.";
            if (Regex.IsMatch(value.Token, @"\A(?:tue|tmr|tmw)_[A-Za-z0-9_-]{43}\z"))
                return "This looks like a Tuesday key. Use an access token from the sending service instead.";
            if (value.Token != "" && !Valid(value.Token)) return "Check the access token for spaces or invalid characters.";
        }
        return null;
    }
}
