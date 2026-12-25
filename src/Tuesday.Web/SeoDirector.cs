using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public record SearchTerm(string Query,long Views,long Clicks,decimal Position)
{
    public decimal Ctr => Math.Round(100m * Clicks / Views,2);
    public bool Opportunity => Views >= 100 && (Position is >= 4 and <= 15 || Position <= 3 && Clicks * 100m < Views * 3m);
}
public record SearchSnapshot(DateOnly Start,DateOnly End,SearchTerm[] Terms);
public record SeoDecision(DateOnly Day,Guid Campaign,string Priority,string Action,int Opportunities,int RivalTerms);
public record SeoCampaign(Guid Id,string Name,DateOnly Through,PerformanceSignal Website,PerformanceSignal Search,
    SearchSnapshot? Snapshot,string[] Rivals,SeoDecision Decision);
public record SeoReport(SeoCampaign[] Campaigns,SeoDecision[] History,string[] Brands,SourceHistory[] Watches);

public sealed class SeoDirector(TuesdayDbContext db, ITenantContext tenant,AnalyticsCollection collector,KnowledgeImports imports)
{
    private const string Key = "seo.decisions";
    private static SeoDecision[] Decode(IntegrationSetting? row) =>
        row == null ? [] : JsonSerializer.Deserialize<SeoDecision[]>(row.ProtectedData)!;

    public static SeoDecision Decide(DateOnly today,Guid id,List<CampaignDay> days,DateOnly through,
        SearchSnapshot? snapshot,int rivals)
    {
        var count = snapshot?.End == through ? snapshot.Terms.Count(x => x.Opportunity) : 0;
        SeoDecision Pick(string priority,string action) => new(today,id,priority,action,count,rivals);
        foreach (var stream in new[] { "Website","Search" })
        {
            var rows = days.Where(x => x.Stream == stream && x.Day > through.AddDays(-14) && x.Day <= through).ToList();
            var signal = CampaignIntelligence.Compare(stream,rows,through);
            if (!AnalyticsCollection.Declined(signal,rows)) continue;
            var a = signal.Recent;
            var b = signal.Previous;
            if (b.Responses > 0 && a.Responses * (decimal)b.Volume <= b.Responses * (decimal)a.Volume * 0.8m)
                return stream == "Website"
                    ? Pick("Recover conversion","Test a shorter enquiry form. Compare lead events per session after seven complete days.")
                    : Pick("Recover search clicks","Test a title matching search intent. Compare organic click rate after seven complete days.");
            return stream == "Website"
                ? Pick("Restore traffic","Check campaign tagging and distribution before changing copy. Track sessions for seven days.")
                : Pick("Restore visibility","Check indexing and page changes. Compare impressions over the next seven days.");
        }
        if (count > 0) return Pick("Improve rankings","Use the highest impression opportunity to test one page heading. Track position and click rate.");
        if (rivals > 0) return Pick("Review comparison demand","Review competitor queries against approved product facts before drafting a comparison.");
        return Pick("Monitor","Keep collecting comparable data. No priority change is supported yet.");
    }

    public async Task<SeoReport> Inspect(CancellationToken ct)
    {
        if (!tenant.IsResolved || tenant.Role != TenantRole.Admin) throw new UnauthorizedAccessException();
        var today = SalesBook.Today;
        var campaigns = await db.Set<Campaign>().AsNoTracking().Where(c => c.Start <= today && c.End >= today)
            .OrderBy(c => c.Name).ToListAsync(ct);
        var brands = await db.Set<KnowledgeEntry>().Where(x => x.Kind == "Competitor" && x.AgentUse &&
            x.State == KnowledgeState.Approved && x.PartnerId == null && x.Title.Length >= 3)
            .Select(x => x.Title).Distinct().OrderBy(x => x).ToArrayAsync(ct);
        var history = Decode(await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == Key,ct));
        var records = await db.Set<CampaignDay>().AsNoTracking().Where(x => x.Day >= today.AddDays(-17) &&
            x.Day < today && (x.Stream == "Search" || x.Stream == "Website")).ToListAsync(ct);
        var feeds = await db.IntegrationSettings.AsNoTracking().Where(x => x.Provider.StartsWith("stats:"))
            .Select(x => x.Provider).ToListAsync(ct);
        var results = new List<SeoCampaign>();
        foreach (var campaign in campaigns)
        {
            var id = campaign.Id;
            var end = today.AddDays(feeds.Any(x => x.StartsWith($"stats:{id:N}:",StringComparison.Ordinal)) ? -4 : -1);
            var days = records.Where(x => x.CampaignId == id).ToList();
            var snapshot = feeds.Contains(AnalyticsCollection.Key(id,"Search"))
                ? (await collector.Current(id,"Search")).Feed?.Keywords : null;
            var matches = snapshot?.End == end ? snapshot.Terms.Where(x =>
                brands.Any(b => x.Query.Contains(b,StringComparison.OrdinalIgnoreCase))).Select(x => x.Query).ToArray() : [];
            results.Add(new(id,campaign.Name,end,CampaignIntelligence.Compare("Website",days,end),
                CampaignIntelligence.Compare("Search",days,end),snapshot,matches,
                Decide(today,id,days,end,snapshot,matches.Length)));
        }
        return new(results.ToArray(),history,brands,(await imports.List(ct)).Where(x => x.Watch).ToArray());
    }

    // Persist aggregate decisions only. Query text stays inside the protected Search Console feed.
    public async Task<int> Record(CancellationToken ct)
    {
        var report = await Inspect(ct);
        var decisions = report.Campaigns.Select(x => x.Decision).ToArray();
        if (decisions.Length == 0) return 0;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == Key,ct);
        if (row == null)
        {
            row = new() { TenantId = tenant.TenantId!.Value, Provider = Key, ProtectedData = "" };
            db.Add(row);
        }
        row.ProtectedData = JsonSerializer.Serialize(decisions.Concat(report.History.Where(x =>
            x.Day < SalesBook.Today && x.Day >= SalesBook.Today.AddDays(-29))));
        row.Revision++;
        row.Updated = DateTimeOffset.UtcNow;
        return decisions.Count(x => x.Priority != "Monitor");
    }

    public static async Task<GrowthItem[]> Findings(TuesdayDbContext db,CancellationToken ct)
    {
        var history = Decode(await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == Key,ct));
        var today = SalesBook.Today;
        var active = history.Where(x => x.Day == today && x.Priority != "Monitor").ToArray();
        if (active.Length == 0) return [];
        var names = await db.Set<Campaign>().Where(x => x.Start <= today && x.End >= today)
            .ToDictionaryAsync(x => x.Id,x => x.Name,ct);
        return active.Where(x => names.ContainsKey(x.Campaign)).Select(x => new GrowthItem("SEO",
            $"{names[x.Campaign]} · {x.Priority}",x.Action,$"/growth/seo#c-{x.Campaign}")).ToArray();
    }
}
