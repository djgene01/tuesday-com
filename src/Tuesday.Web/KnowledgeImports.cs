using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;

namespace Tuesday.Web;

public record SourceFact(string Kind, string Title, string Digest, Guid Id);
public record SourceHistory(Guid Owner, string Product, string Source, SourceFact[] Facts,
    SourceFact[] Outdated, Guid? Idea, string Status, DateTimeOffset Checked, bool Watch);

public sealed class KnowledgeImports(TuesdayDbContext db, ITenantContext tenant)
{
    public const string Product = "HR For I.T";
    public const string Home = "https://www.hrforit.co.za/";
    public const string Pricing = Home + "pricing";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2_000_000 };
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private Guid Admin() => tenant.IsResolved && tenant.Role == TenantRole.Admin && tenant.UserId is Guid id
        ? id : throw new UnauthorizedAccessException();
    internal static SourceHistory Decode(IntegrationSetting row) => JsonSerializer.Deserialize<SourceHistory>(row.ProtectedData)!;

    public async Task<SourceHistory[]> List(CancellationToken ct = default)
    {
        Admin();
        var rows = await db.IntegrationSettings.AsNoTracking()
            .Where(x => x.Provider.StartsWith("learn:") || x.Provider.StartsWith("watch:"))
            .OrderByDescending(x => x.Updated).ToListAsync(ct);
        return rows.Select(Decode).ToArray();
    }

    public async Task<SourceHistory> Scan(string product, string source, string document, bool? watch = null,
        CancellationToken ct = default, int? expected = null)
    {
        var owner = Admin();
        product = product.Trim();
        source = source.Trim();
        bool web = source is Home or Pricing;
        if (web) product = Product;
        if (source.Length is 0 or > 180 || product.Length is 0 or > 100 || source.Any(char.IsControl) ||
            product.Any(char.IsControl) || !web && (source.Contains("://") || document.Length > 100_000))
            throw new InvalidDataException("Use a product name and a short document label. Paste up to 100,000 characters.");
        var key = (web ? "watch:" : "learn:") + Hash((product + "\n" + source).ToUpperInvariant())[..32];
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == key,ct);
        if (expected != null && row?.Revision != expected) throw new InvalidDataException("Source changed. Refresh to retry.");
        var old = row == null ? null : Decode(row);
        var now = DateTimeOffset.UtcNow;
        var auto = web && (watch ?? old?.Watch ?? false);
        async Task<SourceHistory> Store(SourceHistory value, bool notify)
        {
            if (row == null)
            {
                row = new() { TenantId = tenant.TenantId!.Value, Provider = key, ProtectedData = "" };
                db.Add(row);
            }
            row.Updated = value.Checked;
            row.Revision++;
            row.ProtectedData = JsonSerializer.Serialize(value);
            if (notify) db.Add(Notification.Create(row.TenantId,owner,NotificationKind.Automation,
                "Knowledge review",value.Status,"/knowledge/import"));
            await db.SaveChangesAsync(ct);
            return value;
        }
        Finding[] findings;
        try
        {
            if (web)
            {
                using var response = await Client.GetAsync(source,ct);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException();
                document = await response.Content.ReadAsStringAsync(ct);
            }
            findings = KnowledgeExtractor.Parse(document,source == Pricing);
            if (source == Home)
            {
                findings = findings.Where(x => x.Kind == "Feature").ToArray();
                if (findings.Length == 0) throw new InvalidDataException("No feature cards found. Previous scan kept.");
            }
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or System.Text.RegularExpressions.RegexMatchTimeoutException ||
            e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            var error = e is InvalidDataException ? e.Message : "Source unavailable. Previous facts retained.";
            if (!web || old == null) throw new InvalidDataException(error);
            return await Store(old with { Watch = auto, Owner = owner, Checked = now, Status = error },old.Status != error);
        }

        var titles = findings.Select(x => x.Title).ToArray();
        var existing = await db.Set<KnowledgeEntry>().AsNoTracking().Where(x => x.Product == product &&
            titles.Contains(x.Title) && x.State != KnowledgeState.Archived && x.PartnerId == null)
            .Select(x => new { x.Title,x.Body,x.Kind,x.Id,x.Price,x.Unit }).ToListAsync(ct);
        Guid Draft(Finding f)
        {
            var entry = new KnowledgeEntry { TenantId = tenant.TenantId!.Value, AuthorId = owner, Kind = f.Kind,
                Title = f.Title, Body = f.Body, Product = product, Source = source, Price = f.Price, Unit = f.Unit,
                Updated = now, Revision = 1, State = KnowledgeState.Draft };
            db.Add(entry);
            db.Add(AuditEntry.Record(entry.TenantId,owner,"knowledge.import","KnowledgeEntry",entry.Id.ToString(),
                $"source={key}, kind={entry.Kind}"));
            return entry.Id;
        }
        List<SourceFact> facts = [];
        List<Finding> created = [];
        foreach (var f in findings)
        {
            var digest = Hash(JsonSerializer.Serialize(f));
            var prior = old?.Facts.FirstOrDefault(x => x.Digest == digest);
            if (prior != null) { facts.Add(prior); continue; }
            var match = existing.FirstOrDefault(x => x.Kind == f.Kind && x.Title == f.Title &&
                x.Body == f.Body && x.Price == f.Price && x.Unit == f.Unit);
            if (match == null) created.Add(f);
            facts.Add(new(f.Kind,f.Title,digest,match?.Id ?? Draft(f)));
        }
        var missing = (old?.Facts ?? []).Except(facts).ToArray();
        var outdated = (old?.Outdated ?? []).Concat(missing).DistinctBy(x => x.Id)
            .Where(x => !facts.Any(y => y.Id == x.Id)).ToArray();
        var features = created.Where(f => f.Kind == "Feature").ToArray();
        var idea = old?.Idea;
        if (features.Length > 0)
        {
            var name = $"{product} • {features[0].Title}";
            var angle = old == null ? "Product spotlight" : "Release candidate";
            idea = Draft(new("Campaign idea", name[..Math.Min(140,name.Length)],
                $"{angle} for {product}. Confirm availability and release dates before making claims.\n" +
                "Show prospective customers how one workflow changes. Pair a LinkedIn walkthrough with a Facebook demo invitation. Track demo bookings.\n" +
                string.Join("\n",features.Take(6).Select(x => "• " + x.Title))));
        }
        var status = $"{created.Count} new drafts, {missing.Length} changed or missing facts.";
        return await Store(new(owner, product,source,facts.ToArray(),outdated,idea,status,now,auto),
            expected != null && (created.Count > 0 || missing.Length > 0));
    }
}

public sealed class KnowledgeWorker(IServiceScopeFactory factory, ILogger<KnowledgeWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        var pulse = pulses.Register("Knowledge imports", timer.Period);
        while (await timer.WaitForNextTickAsync(ct))
        {
            pulse.Tick();
            try
            {
                await using var batch = factory.CreateAsyncScope();
                var db = batch.ServiceProvider.GetRequiredService<TuesdayDbContext>();
                var cutoff = DateTimeOffset.UtcNow.AddDays(-1);
                var jobs = await db.IntegrationSettings.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Provider.StartsWith("watch:") && x.Updated < cutoff)
                    .OrderBy(x => x.Updated).ToListAsync(ct);
                foreach (var job in jobs)
                {
                    try
                    {
                        await using var scope = factory.CreateAsyncScope();
                        var services = scope.ServiceProvider;
                        var context = services.GetRequiredService<TuesdayDbContext>();

                        var feed = KnowledgeImports.Decode(job);
                        if (!feed.Watch || feed.Source is not (KnowledgeImports.Home or KnowledgeImports.Pricing)) continue;
                        var admin = await context.Memberships.IgnoreQueryFilters().AnyAsync(m => m.TenantId == job.TenantId &&
                            m.UserId == feed.Owner && m.Role == TenantRole.Admin, ct);
                        if (!admin) continue;
                        services.GetRequiredService<ITenantContextSetter>().Resolve(job.TenantId, feed.Owner,
                            TenantRole.Admin);
                        await services.GetRequiredService<KnowledgeImports>().Scan(feed.Product,feed.Source,"",true,ct,job.Revision);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    { log.LogWarning("Knowledge sync skipped ({Kind})", e.GetType().Name); }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogWarning("Knowledge polling failed ({Kind})", e.GetType().Name); }
        }
    }
}
