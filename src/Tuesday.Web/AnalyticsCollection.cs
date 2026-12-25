using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed class AnalyticsCollection(TuesdayDbContext db, ITenantContext tenant, ConnectionStore connections,
    IDataProtectionProvider protection, AnalyticsReader reader)
{
    public static string Key(Guid campaign, string stream) => $"stats:{campaign:N}:{stream}";
    private IDataProtector Protector(IntegrationSetting row) =>
        protection.CreateProtector("Tuesday.Analytics.v1", row.TenantId.ToString(), row.Provider);
    internal AnalyticsFeed Decode(IntegrationSetting row) =>
        JsonSerializer.Deserialize<AnalyticsFeed>(Protector(row).Unprotect(row.ProtectedData))!;
    private void Store(IntegrationSetting row, AnalyticsFeed feed)
    {
        row.ProtectedData = Protector(row).Protect(JsonSerializer.Serialize(feed));
        row.Revision++;
    }

    public async Task<(AnalyticsFeed? Feed, int Revision)> Current(Guid campaign, string stream)
    {
        if (tenant.Role != TenantRole.Admin) return (null,0);
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == Key(campaign,stream));
        if (row == null) return (null,0);
        try { return (Decode(row) with { Credential = "" }, row.Revision); }
        catch (CryptographicException) { return (null,row.Revision); }
    }

    public async Task<string?> Configure(Guid campaign, string stream, int revision, string account,
        string filter, string credential, bool dedicated, bool remove, int? googleRevision = null, CancellationToken ct = default)
    {
        if (tenant.Role != TenantRole.Admin || !CampaignIntelligence.Streams.Contains(stream) ||
            !await db.Set<Campaign>().AnyAsync(c => c.Id == campaign)) return "Select a valid campaign.";
        string? subject = null;
        var key = Key(campaign, stream);
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key);
        if (revision != (row?.Revision ?? 0)) return "Settings changed. Refresh the page.";
        if (remove)
        {
            if (row == null) return "Already disconnected.";
            db.Remove(row);
        }
        else
        {
            if (stream is "Website" or "Search")
            {
                if (stream == "Website" && (!Regex.IsMatch(account, @"\A[0-9]{1,24}\z") || filter.Length is 0 or > 256))
                    return "Enter the numeric property ID and exact campaign name.";
                if (stream == "Search" && (account.Length > 500 || filter.Length > 1500 ||
                    !(account.StartsWith("sc-domain:", StringComparison.Ordinal) || account.StartsWith("https://", StringComparison.Ordinal)) ||
                    !Uri.TryCreate(filter, UriKind.Absolute, out var page) || page.Scheme != "https"))
                    return "Check the site property and exact HTTPS page.";
                if (googleRevision.HasValue)
                {
                    var grant = connections.ReportsGrant();
                    if (googleRevision != grant.Revision || !grant.SignedIn) return "Google account changed. Refresh and reconnect.";
                    var options = await reader.Properties(connections,grant.Owner,stream,ct);
                    if (options.Issue != null) return options.Issue;
                    if (!options.Properties.Any(x => x.Id == account)) return "Select an accessible property.";
                    if (stream == "Search" && !MatchesSite(account,filter)) return "Choose a canonical HTTPS page inside this property.";
                    if (connections.ReportsGrant().Revision != grant.Revision) return "Google account changed. Refresh and reconnect.";
                    credential = "";
                    subject = grant.Owner;
                }
                else
                {
                    if (credential == "" && row != null) credential = Decode(row).Credential;
                    try
                    {
                        if (credential.Length > 12000) return "Check the JSON key size.";
                        var json = JsonSerializer.Deserialize<JsonElement>(credential);
                        if (json.GetProperty("type").GetString() != "service_account" ||
                            string.IsNullOrEmpty(json.GetProperty("client_email").GetString())) return "Use a service account key.";
                        using var rsa = RSA.Create();
                        rsa.ImportFromPem(json.GetProperty("private_key").GetString());
                    }
                    catch (Exception) { return "Paste a valid Google service account JSON key."; }
                }
            }
            else
            {
                var connection = connections.Read(stream);
                if (!dedicated || connection.Account == "" || connection.Account != account || connection.Token == "" ||
                    !connection.Enabled) return "Confirm the dedicated account and enable the matching integration.";
                if (stream == "LinkedIn" && !account.StartsWith("urn:li:organization:", StringComparison.Ordinal))
                    return "LinkedIn reporting needs an organisation connection.";
                filter = credential = "";
            }
            if (row == null)
            {
                row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
                db.Add(row);
            }
            Store(row, new(tenant.UserId!.Value, campaign, stream, account, filter, credential, GoogleSubject: subject));
            row.Updated = DateTimeOffset.UnixEpoch;
        }
        db.Add(AuditEntry.Record(tenant.TenantId!.Value, tenant.UserId, remove ? "analytics.disconnect" : "analytics.connect",
            "Campaign", campaign.ToString(), stream));
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return "Settings changed. Refresh and try again."; }
        return null;
    }

    public static bool MatchesSite(string property,string filter)
    {
        if (!Uri.TryCreate(filter,UriKind.Absolute,out var page) || page.Scheme != "https" || page.UserInfo != "" || page.Fragment != "") return false;
        if (property.StartsWith("sc-domain:",StringComparison.Ordinal))
        {
            var domain = property[10..];
            return page.IdnHost.Equals(domain,StringComparison.OrdinalIgnoreCase) ||
                page.IdnHost.EndsWith("." + domain,StringComparison.OrdinalIgnoreCase);
        }
        return Uri.TryCreate(property,UriKind.Absolute,out var site) && site.Scheme == page.Scheme &&
            site.Authority == page.Authority && page.AbsolutePath.StartsWith(site.AbsolutePath,StringComparison.Ordinal);
    }

    private Task<string> GoogleAccess(AnalyticsFeed feed,CancellationToken ct) =>
        feed.GoogleSubject is string subject ? reader.ReportsToken(connections,subject,ct) : reader.GoogleToken(feed.Credential,ct);

    public async Task Collect(string key, int revision, CancellationToken ct)
    {
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key && x.Revision == revision, ct);
        if (row == null) return;
        var feed = Decode(row);
        if (feed.Owner != tenant.UserId) return;
        var end = SalesBook.Today.AddDays(-4);
        var campaign = await db.Set<Campaign>().SingleOrDefaultAsync(c => c.Id == feed.Campaign, ct);
        var status = "";
        var alert = feed.Alert;
        var link = $"/marketing/collection?id={feed.Campaign}&stream={feed.Stream}";
        var title = $"{feed.Stream} Â· {campaign?.Name}";
        void Notify(string text) => db.Add(Notification.Create(row.TenantId, feed.Owner, NotificationKind.Automation,
            title[..Math.Min(100, title.Length)], text, link));
        if (campaign == null || tenant.Role != TenantRole.Admin) status = "Campaign or administrator unavailable.";
        else if (end < campaign.Start || end.AddDays(-13) > campaign.End) status = "Outside campaign reporting dates.";
        else
        {
            var start = end.AddDays(-13);
            var days = await db.Set<CampaignDay>().Where(x => x.CampaignId == feed.Campaign && x.Stream == feed.Stream &&
                x.Day >= start && x.Day <= end).ToListAsync(ct);
            var missing = Enumerable.Range(0,14).Select(n => end.AddDays(-n)).Where(day => day >= campaign.Start &&
                day <= campaign.End && days.All(x => x.Day != day)).ToArray();
            try
            {
                string token = "", version = "";
                if (missing.Length > 0)
                {
                    if (feed.Stream is "Website" or "Search") token = await GoogleAccess(feed,ct);
                    else
                    {
                        var settings = connections.Read(feed.Stream);
                        if (!settings.Enabled || settings.Account != feed.Account || settings.Token == "")
                            throw new InvalidOperationException();
                        token = settings.Token;
                        version = settings.Version;
                    }
                    foreach (var day in missing)
                    {
                        var counts = await reader.Read(feed,day,token,version,ct);
                        if (counts is not { } pair || pair.Volume < 0 || pair.Responses < 0 ||
                            pair.Volume == 0 && pair.Responses > 0 || feed.Stream == "Search" && pair.Responses > pair.Volume) continue;
                        var item = new CampaignDay { TenantId = row.TenantId, CampaignId = feed.Campaign,
                            Stream = feed.Stream, Day = day, Source = feed.Source, Revision = 1,
                            Volume = pair.Volume, Responses = pair.Responses };
                        days.Add(item);
                        db.Add(item);
                    }
                }
                status = $"{days.Count}/14 days available through {end:yyyy-MM-dd}. Existing records preserved.";
                if (feed.Stream == "Search" && feed.Keywords?.End != end)
                {
                    try
                    {
                        if (token == "") token = await GoogleAccess(feed,ct);
                        var snapshot = await reader.Keywords(feed,campaign.Start > start ? campaign.Start : start,
                            campaign.End < end ? campaign.End : end,token,ct);
                        feed = feed with { Keywords = snapshot };
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    { status += " Keyword refresh failed. Check Search Console permissions and quota."; }
                }
                var trend = CampaignIntelligence.Compare(feed.Stream,days,end);
                if (alert != end && Declined(trend,days))
                {
                    Notify($"Weekly performance fell by at least 20% through {end:yyyy-MM-dd}. " + trend.Recommendation);
                    alert = end;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                status = e is HttpRequestException { StatusCode: { } code } ? $"Provider returned HTTP {(int)code}. Check permissions and quota."
                    : "Collection failed. Check account, credentials and provider settings.";
                if (feed.GoogleSubject != null) status = "Google reporting unavailable. Reconnect the original account and check property access.";
                if (status != feed.Status) Notify(status);
            }
        }
        Store(row, feed with { Status = status, Alert = alert });
        row.Updated = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public static bool Declined(PerformanceSignal signal, List<CampaignDay> days)
    {
        var a = signal.Recent;
        var b = signal.Previous;
        return a.Days == 7 && b.Days == 7 && a.Volume >= 100 && b.Volume >= 100 &&
            days.Select(x => x.Source).Distinct().Count() == 1 &&
            (a.Volume <= b.Volume * 0.8m || b.Responses > 0 &&
                (decimal)a.Responses * b.Volume <= (decimal)b.Responses * a.Volume * 0.8m);
    }
}

public sealed class AnalyticsWorker(IServiceScopeFactory factory, ILogger<AnalyticsWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var batch = factory.CreateAsyncScope();
                var db = batch.ServiceProvider.GetRequiredService<TuesdayDbContext>();
                var today = SalesBook.Today;
                var cutoff = new DateTimeOffset(today.ToDateTime(new TimeOnly(5,0)), TimeSpan.FromHours(2)).ToUniversalTime();
                if (cutoff > DateTimeOffset.UtcNow) cutoff = cutoff.AddDays(-1);
                var jobs = await db.IntegrationSettings.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Provider.StartsWith("stats:") && x.Updated < cutoff)
                    .OrderBy(x => x.Updated).Take(40).ToListAsync(ct);
                foreach (var job in jobs)
                {
                    try
                    {
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var context = services.GetRequiredService<TuesdayDbContext>();
                        var collector = services.GetRequiredService<AnalyticsCollection>();
                        var feed = collector.Decode(job);
                        var admin = await context.Memberships.IgnoreQueryFilters().AnyAsync(m => m.TenantId == job.TenantId &&
                            m.UserId == feed.Owner && m.Role == TenantRole.Admin, ct);
                        services.GetRequiredService<ITenantContextSetter>().Resolve(job.TenantId, feed.Owner,
                            admin ? TenantRole.Admin : TenantRole.Guest);
                        await collector.Collect(job.Provider, job.Revision, ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Analytics sync skipped ({Kind})", e.GetType().Name); }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogWarning("Analytics polling failed ({Kind})", e.GetType().Name); }
        }
    }
}
