using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record DirectorIdea(string Channel, string Finding, string Metric, decimal? RecentRate,
    decimal? PriorRate, string Experiment, string? PublishAt, string Timing, Guid? ExampleId);
public sealed record DirectorPlan(Guid CampaignId, string Name, int Revision, DateOnly Start, CampaignReport Report,
    DirectorIdea[] Ideas);
public sealed record FollowUp(Guid Id, int Revision, Guid? ImageId, string? ImageIssue, string Link);

public static class MarketingDirector
{
    public const string Mission = "Write a weekly executive marketing report. Lead with the biggest decision. " +
        "Summarise spend, leads, linked sales when available and material channel declines with reporting dates. " +
        "Separate missing data from poor results. Recommend one controlled follow-up, a replacement caption, " +
        "a visual concept, a proposed SAST test slot and a success measure. Do not attribute daily results to individual posts.";

    public static DirectorIdea Analyse(PerformanceSignal signal, List<CampaignDay> history, DateOnly through,
        DateOnly first, DateOnly last, HashSet<DateOnly> occupied, Guid? example)
    {
        var rows = history.Where(x => x.Stream == signal.Stream && x.Day <= through && x.Day > through.AddDays(-56)).ToList();
        var recent = rows.Where(x => x.Day > through.AddDays(-14)).ToList();
        var comparable = recent.Count == 14 && recent.Select(x => x.Source).Distinct().Count() == 1 &&
            signal.Recent.Volume >= 100 && signal.Previous.Volume >= 100;
        var finding = !comparable ? "Insufficient data" :
            AnalyticsCollection.Declined(signal, recent) ? "Decline ≥20%" :
            signal.Recent.RatePercent < signal.Previous.RatePercent ? "Watch rate" : "Monitor";
        var experiment = !comparable ? "Establish a baseline. Keep the audience and offer fixed." :
            signal.Recent.RatePercent < signal.Previous.RatePercent ? "Change the opening line alone. Compare engagement rate." :
            signal.Recent.Volume < signal.Previous.Volume ? "Keep the message fixed and test distribution time." :
            "Keep the message and test a new visual.";
        var ranked = rows.GroupBy(x => x.Day.DayOfWeek)
            .Where(g => g.Count() >= 3 && g.Sum(x => (long)x.Volume) >= 100)
            .ToDictionary(g => g.Key, g => g.Sum(x => (decimal)x.Responses) / g.Sum(x => (long)x.Volume));
        var evidence = ranked.Count >= 2 && rows.Select(x => x.Source).Distinct().Count() == 1;
        var candidates = Enumerable.Range(0, Math.Clamp(last.DayNumber - first.DayNumber + 1, 0, 7))
            .Select(first.AddDays).Where(day => !occupied.Contains(day)).ToList();
        var best = candidates.Where(d => evidence && ranked.ContainsKey(d.DayOfWeek))
            .OrderByDescending(d => ranked[d.DayOfWeek]).Cast<DateOnly?>().FirstOrDefault();
        DateOnly? choice = best ?? candidates.Cast<DateOnly?>().FirstOrDefault();
        var timing = choice == null ? "No free campaign day in the next seven days." :
            best != null ? $"Strongest available measured weekday ({ranked[best.Value.DayOfWeek]*100:0.##}% pooled rate). 09:00 SAST is a test hour." :
            "First available campaign day. Test 09:00 SAST until sufficient weekday data exists.";
        return new(signal.Stream, finding, signal.Metric, signal.Recent.RatePercent, signal.Previous.RatePercent,
            experiment, choice?.ToString("yyyy-MM-dd'T09:00'", System.Globalization.CultureInfo.InvariantCulture), timing, example);
    }

    public static async Task<DirectorPlan?> PlanAsync(TuesdayDbContext db, Guid id)
    {
        var campaign = await db.Set<Campaign>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id);
        if (campaign == null) return null;
        var through = await CampaignIntelligence.Through(db,id);
        var report = (await CampaignIntelligence.ReportsAsync(db,[campaign],through)).Single();
        var ideas = await IdeasAsync(db,campaign,report);
        return new(id,campaign.Name,campaign.Revision,campaign.Start,report,ideas);
    }

    public static async Task<DirectorIdea[]> IdeasAsync(TuesdayDbContext db, Campaign campaign, CampaignReport report)
    {
        var first = SalesBook.Today.AddDays(1);
        if (campaign.Start > first) first = campaign.Start;
        var last = DateOnly.FromDayNumber(Math.Min(first.DayNumber + 6, campaign.End.DayNumber));
        var history = await db.Set<CampaignDay>().AsNoTracking().Where(x => x.CampaignId == campaign.Id &&
            x.Day <= report.Through && x.Day > report.Through.AddDays(-56)).ToListAsync();
        var calendar = await db.Set<Creative>().AsNoTracking().Where(x => x.Day >= first && x.Day <= last)
            .Select(x => new { x.Day, x.Channel }).ToListAsync();
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(2)).ToUniversalTime();
        var until = from.Year == 9999 ? DateTimeOffset.MaxValue : from.AddDays(7);
        var upcoming = await db.Set<Delivery>().AsNoTracking().Where(x => x.ScheduledAt >= from && x.ScheduledAt < until &&
            (x.State == DeliveryState.Scheduled || x.State == DeliveryState.Paused))
            .Select(x => new { x.Channel,x.ScheduledAt }).ToListAsync();
        var examples = await (from d in db.Set<Delivery>() join c in db.Set<Creative>() on d.CreativeId equals c.Id
            where d.State == DeliveryState.Accepted && c.CampaignId == campaign.Id && c.State == CreativeState.Published
            orderby d.Decided descending select new { c.Id, c.Channel }).ToListAsync();
        return report.Signals.Where(x => MarketingDesk.DeliveryChannels.Contains(x.Stream)).Select(signal =>
        {
            var taken = calendar.Where(c => c.Channel == signal.Stream).Select(c => c.Day).ToHashSet();
            foreach (var item in upcoming.Where(x => x.Channel.ToString() == signal.Stream))
                taken.Add(DateOnly.FromDateTime(item.ScheduledAt!.Value.ToOffset(TimeSpan.FromHours(2)).DateTime));
            return Analyse(signal,history,report.Through,first,last,taken,examples.FirstOrDefault(x => x.Channel == signal.Stream)?.Id);
        }).OrderByDescending(x => x.Finding == "Decline ≥20%").ThenByDescending(x => x.Finding == "Watch rate").ToArray();
    }

    public static async Task<(FollowUp? Draft,string? Error)> PrepareAsync(TuesdayDbContext db, MarketingDesk desk,
        HermesExperts hermes, VisualDesk visuals, Guid campaignId, int revision, string channel,
        string proposed, bool image, CancellationToken ct)
    {
        if (!desk.Team || !MarketingDesk.DeliveryChannels.Contains(channel)) return (null,"Campaign unavailable.");
        if (!await ProductLaunches.SourceCurrent(db,campaignId))
            return (null,"The product feature needs review before preparing follow-up content.");
        var plan = await PlanAsync(db,campaignId);
        var idea = plan?.Ideas.SingleOrDefault(x => x.Channel == channel);
        if (plan == null || plan.Revision != revision || idea?.PublishAt == null || idea.PublishAt != proposed)
            return (null,"Campaign or calendar changed. Refresh the director plan.");
        var campaign = await db.Set<Campaign>().AsNoTracking().SingleAsync(x => x.Id == campaignId,ct);
        var original = await desk.Visible.Where(x => x.Id == idea.ExampleId).Select(x => x.Copy).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(campaign.Brief) && original == null)
            return (null,"Add a campaign brief or published example before generating a follow-up.");
        string copy;
        try
        {
            copy = await hermes.DraftAsync("Social Media Manager",
                "Return only one public-facing replacement caption with a single call to action. " +
                "Use only supplied product facts. Omit internal instructions, unverified claims and performance data.",
                [],ct,new { campaign.Name, campaign.Brief, channel, original, idea.Experiment });
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        { return (null,"Hermes could not prepare a caption. Check the Social Media Manager model and connection."); }
        var check = await PlanAsync(db,campaignId);
        if (!await ProductLaunches.SourceCurrent(db,campaignId) || check?.Revision != revision || check.Ideas.Single(x => x.Channel == channel) != idea)
            return (null,"Campaign or timing changed while drafting. Refresh the plan.");
        var date = DateTime.ParseExact(proposed,"yyyy-MM-dd'T'HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        var draft = new Creative { CampaignId = campaignId, Channel = channel, Day = DateOnly.FromDateTime(date),
            Time = TimeOnly.FromDateTime(date), Title = $"{channel} follow-up · {date:dd MMM}", Copy = copy };
        var issue = await desk.SaveAsync(null,draft,null,false);
        if (issue != null) return (null,issue);
        var saved = db.ChangeTracker.Entries<Creative>().Single(x => x.Entity.CampaignId == campaignId &&
            x.Entity.Channel == channel && x.Entity.Day == draft.Day).Entity;
        Guid? visual = null;
        string? warning = null;
        if (image)
        {
            try
            {
                var prompt = $"Create a companion visual for this {channel} post. No text. {copy}";
                var result = await visuals.QueueAsync(ExpertDesk.Director,prompt[..Math.Min(prompt.Length,3000)],
                    "square","medium",saved.Id,null,ct);
                visual = result.Job?.Id;
                warning = result.Error;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { warning = "Check Image studio before retrying."; }
        }
        return (new(saved.Id,saved.Revision,visual,warning,"/marketing?view=edit&id="+saved.Id),null);
    }
}
