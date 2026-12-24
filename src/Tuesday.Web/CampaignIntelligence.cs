using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record WeekTotals(int Days, long Volume, long Responses)
{
    public decimal? RatePercent => Volume == 0 ? null : Math.Round(100m * Responses / Volume, 2);
}

public sealed record PerformanceSignal(string Stream, string Metric, WeekTotals Recent, WeekTotals Previous,
    DateOnly? Latest, string Recommendation);

public sealed record CampaignReport(Guid Id, string Name, DateOnly Through, PerformanceSignal[] Signals,
    int Wins, decimal RevenueZar, int PriorWins, decimal PriorRevenueZar);

public static class CampaignIntelligence
{
    public static readonly string[] Streams = ["Facebook", "LinkedIn", "Instagram", "Search", "Website"];

    public static PerformanceSignal Compare(string stream, IEnumerable<CampaignDay> records, DateOnly through)
    {
        var rows = records.Where(x => x.Stream == stream && x.Day <= through && x.Day > through.AddDays(-14)).ToArray();
        WeekTotals Week(IEnumerable<CampaignDay> days) =>
            new(days.Count(), days.Sum(x => (long)x.Volume), days.Sum(x => (long)x.Responses));
        var recent = Week(rows.Where(x => x.Day > through.AddDays(-7)));
        var prior = Week(rows.Where(x => x.Day <= through.AddDays(-7)));
        var (metric, experiment) = stream switch
        {
            "Website" => ("Leads / sessions", "Test a shorter enquiry form on the landing page."),
            "Search" => ("Organic clicks / search impressions", "Test a clearer title on a high-impression page."),
            _ => ("Engagements / impressions", "Test a new opening line with the same audience and image.")
        };
        if (stream is "Facebook" or "Instagram" && rows.Any(x => x.Source.StartsWith("Auto ", StringComparison.Ordinal)))
            metric = "Engagements / views";
        var advice = recent.Days + prior.Days < 14 ? "Complete both weeks before comparing rates."
            : rows.Select(x => x.Source).Distinct().Count() > 1 ? "Check changing sources before comparing."
            : recent.Volume == 0 || prior.Volume == 0 ? "Check tracking and exposure before comparing."
            : recent.Volume < 100 || prior.Volume < 100 ? "Low volume. Gather more data before changing the campaign."
            : recent.RatePercent < prior.RatePercent ? experiment
            : recent.Volume < prior.Volume * 0.8m ? "Reach fell over 20%. Check distribution and tracking."
            : "Maintain the current approach and monitor next week.";
        return new(stream, metric, recent, prior, rows.Max(x => (DateOnly?)x.Day), advice);
    }

    public static async Task<DateOnly> Through(TuesdayDbContext db, Guid id)
    {
        var prefix = $"stats:{id:N}:";
        return SalesBook.Today.AddDays(await db.IntegrationSettings.AnyAsync(x => x.Provider.StartsWith(prefix)) ? -4 : -1);
    }

    public static async Task<CampaignReport[]> ReportsAsync(TuesdayDbContext db, Campaign[] campaigns, DateOnly through)
    {
        var ids = campaigns.Select(x => x.Id).ToArray();
        var start = through.AddDays(-13);
        var days = await db.Set<CampaignDay>().AsNoTracking().Where(x => ids.Contains(x.CampaignId)
            && x.Day >= start && x.Day <= through).ToListAsync();
        var won = await db.Set<Deal>().AsNoTracking().Where(x => x.Stage == SalesStage.Won &&
            x.CampaignId != null && ids.Contains(x.CampaignId.Value) && x.Closed >= start && x.Closed <= through)
            .Select(x => new { x.CampaignId, x.Closed, x.Value }).ToListAsync();
        return campaigns.Select(c =>
        {
            var wins = won.Where(x => x.CampaignId == c.Id).ToArray();
            var recent = wins.Where(x => x.Closed > through.AddDays(-7)).ToArray();
            return new CampaignReport(c.Id, c.Name, through,
                Streams.Select(s => Compare(s, days.Where(x => x.CampaignId == c.Id), through)).ToArray(),
                recent.Length, recent.Sum(x => x.Value), wins.Length - recent.Length,
                wins.Sum(x => x.Value) - recent.Sum(x => x.Value));
        }).ToArray();
    }
}
