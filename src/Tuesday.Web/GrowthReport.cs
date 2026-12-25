using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record GrowthReport(DateOnly Day, string Brief, GrowthItem[] Items);
public sealed record GrowthItem(string Area, string Title, string Detail, string Link,
    Guid? CampaignId = null, string? Channel = null);

public static class GrowthAnalysis
{
    public static async Task<GrowthReport> Build(TuesdayDbContext db, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sales = await SalesDirector.Report(db, campaigns: false);
        var today = sales.Today;
        var deals = sales.Priorities.Where(x => x.Stalled || x.FollowUp == null || x.FollowUp <= today)
            .Take(8).Select(x => new GrowthItem("Sales", x.Name,
                $"{x.Company} · R{x.Value:N0} · {x.Stage}. {x.Action}.",
                x.Blocked ? "/integrations?view=outbox" : $"/sales?id={x.Id}")).ToArray();
        var campaigns = await db.Set<Campaign>().AsNoTracking()
            .Where(x => x.Start <= today && x.End >= today.AddDays(-14))
            .OrderByDescending(x => x.End).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Name, x.End }).ToListAsync(ct);
        var feeds = await db.IntegrationSettings.AsNoTracking()
            .Where(x => x.Provider.StartsWith("stats:")).Select(x => x.Provider).ToListAsync(ct);
        var ids = campaigns.Select(c => c.Id).ToArray();
        var history = await db.Set<CampaignDay>().AsNoTracking()
            .Where(x => ids.Contains(x.CampaignId) && x.Day >= today.AddDays(-17) && x.Day < today)
            .ToListAsync(ct);
        var byCampaign = history.ToLookup(x => x.CampaignId);
        List<GrowthItem> declines = [], tracking = [], opportunities = [];
        int comparable = 0;
        foreach (var campaign in campaigns)
        {
            ct.ThrowIfCancellationRequested();
            var prefix = $"stats:{campaign.Id:N}:";
            var sources = feeds.Where(x => x.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
            var through = today.AddDays(sources.Length == 0 ? -1 : -4);
            var rows = byCampaign[campaign.Id].Where(x => x.Day <= through && x.Day > through.AddDays(-14)).ToArray();
            var missing = new List<string>();
            var report = $"/marketing?view=intelligence&id={campaign.Id}";
            foreach (var stream in CampaignIntelligence.Streams)
            {
                var days = rows.Where(x => x.Stream == stream).ToList();
                if (days.Count == 0)
                {
                    if (stream is "Search" or "Website" || sources.Contains(prefix + stream))
                        missing.Add(stream == "Search" ? "SEO" : stream);
                    continue;
                }
                var signal = CampaignIntelligence.Compare(stream,days,through);
                var area = stream switch { "Search" => "SEO", "Website" => "Website", _ => "Social" };
                var prior = signal.Previous;
                var recent = signal.Recent;
                if (days.Count != 14 || days.Select(x => x.Source).Distinct().Count() != 1 ||
                    prior.Volume < 100 || recent.Volume < 100)
                {
                    tracking.Add(new("Tracking",$"{campaign.Name} · {stream}",
                        $"{days.Count}/14 days through {through:dd MMM}. {signal.Recommendation}",report));
                    continue;
                }
                comparable++;
                var evidence = $"Weeks ending {through.AddDays(-7):dd MMM} and {through:dd MMM}. " +
                    $"{signal.Metric} moved from {prior.Responses}/{prior.Volume} ({prior.RatePercent:0.##}%) " +
                    $"to {recent.Responses}/{recent.Volume} ({recent.RatePercent:0.##}%).";
                if (AnalyticsCollection.Declined(signal,days))
                {
                    var actionable = area == "Social" && campaign.End > today;
                    var advice = recent.Volume <= prior.Volume * 0.8m && recent.RatePercent >= prior.RatePercent
                        ? "Check distribution and tracking before changing the message." : signal.Recommendation;
                    declines.Add(new(area,$"{campaign.Name} · {stream} decline", $"{evidence} {advice}",
                        actionable ? $"/marketing/director?id={campaign.Id}" : report,
                        actionable ? campaign.Id : null, actionable ? stream : null));
                }
                else if (recent.Responses > prior.Responses && prior.Responses > 0 &&
                    recent.Responses * (decimal)prior.Volume >= prior.Responses * (decimal)recent.Volume * 1.2m)
                    opportunities.Add(new(area,$"{campaign.Name} · {stream} growth",
                        $"{evidence} Validate the gain with a controlled test before increasing spend.",report));
            }
            if (missing.Count > 0 && campaign.End >= today)
                tracking.Add(new("Tracking",campaign.Name,
                    $"No results for {string.Join(", ",missing)} in the 14 days through {through:dd MMM}. Check collection.",
                    $"/marketing/collection?id={campaign.Id}"));
        }
        if (!campaigns.Any(x => x.End >= today))
            opportunities.Add(new("Marketing","No active campaign","Choose an approved feature for the next launch.",
                "/marketing/launches"));
        var risks = await CustomerDesk.Risks(db,ct);
        var brief = $"{CeoReport.Count(risks.Length,"customer alert")}. {CeoReport.Count(sales.Open,"open deal")} worth R{sales.Pipeline:N0}. " +
            $"{CeoReport.Count(sales.Due,"follow-up")} due, {CeoReport.Count(sales.Stalled,"stalled deal")}. " +
            $"{CeoReport.Count(declines.Count,"material decline")} across {CeoReport.Count(comparable,"comparable channel trend")}. " +
            $"{CeoReport.Count(tracking.Count,"tracking check")}.";
        var strategy = await SeoDirector.Findings(db,ct);
        return new(today,brief,risks.Concat(strategy).Concat(declines).Concat(deals).Concat(opportunities).Concat(tracking).ToArray());
    }
}
