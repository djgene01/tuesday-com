using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record CampaignReturn(Guid Id, string Name, decimal Spend, decimal Budget, int Leads,
    long Clicks, long Impressions, decimal Revenue, int Wins, decimal? Cost)
{
    public decimal? Roi => Spend > 0 && Wins > 0 && Cost.HasValue ? 100 * (Revenue - Cost - Spend) / Spend : null;
}

public sealed record Referral(Guid Id, string Name, int Shared, int Wins, int Losses, decimal Revenue, decimal Open);
public sealed record RevenueBucket(DateOnly Start, DateOnly End, decimal Amount, bool Forecast);
public sealed record DecisionLink(string Label, string Kind, string Url);
public sealed record HealthCheck(string Label, string Detail, string Url, bool Warning);
public sealed record SalesPoint(SalesStage Stage, DateOnly? Closed, DateOnly CloseDate, DateOnly? FollowUp, decimal Value,
    Guid? PartnerId)
{
    public bool Open => Stage is not (SalesStage.Lost or SalesStage.Won);
    public decimal Forecast => Deal.Probability(Stage) * Value / 100m;
}

public sealed class ExecutiveReport(DateOnly today, int days)
{
    public DateOnly Today => today;
    public int Days => days;
    public DateOnly Start => today.AddDays(1 - days);
    public DateOnly Horizon => today.AddDays(days - 1);
    public decimal Won { get; internal set; }
    public decimal Prior { get; internal set; }
    public decimal Open { get; internal set; }
    public decimal Forecast { get; internal set; }
    public int Wins { get; internal set; }
    public int Losses { get; internal set; }
    public decimal? WinRate => Wins + Losses > 0 ? 100m * Wins / (Wins + Losses) : null;
    public decimal? Delta => Prior > 0 ? 100 * (Won - Prior) / Prior : null;
    public int Overdue { get; internal set; }
    public int Stale { get; internal set; }
    public int AtRisk { get; internal set; }
    public int Missing { get; internal set; }
    public int PendingPosts { get; internal set; }
    public int PendingDrafts { get; internal set; }
    public int PendingCreative { get; internal set; }
    public int Pending => PendingCreative + PendingDrafts + PendingPosts;
    public int Unread { get; internal set; }
    public List<DecisionLink> Decisions { get; } = [];
    public List<Notification> Alerts { get; internal set; } = [];
    public List<RevenueBucket> Buckets { get; } = [];
    public List<HealthCheck> Checks { get; } = [];
    public List<CampaignReturn> Campaigns { get; } = [];
    public List<Referral> Partners { get; } = [];
    public decimal Spend => Campaigns.Sum(c => c.Spend);
    public decimal? Roi => Spend > 0 && Campaigns.Sum(c => c.Wins) > 0 && Campaigns.All(c => c.Cost.HasValue)
        ? 100m * (Campaigns.Sum(c => c.Revenue - c.Cost) - Spend) / Spend : null;
    public decimal? Target { get; internal set; }
    public long Leads => Campaigns.Sum(c => (long)c.Leads);
    public int Warnings => Checks.Count(c => c.Warning);

    internal void Calculate(List<SalesPoint> sales)
    {
        var closed = sales.Where(x => x.Closed >= Start && x.Closed <= today).ToList();
        Wins = closed.Count(x => x.Stage == SalesStage.Won);
        Losses = closed.Count(x => x.Stage == SalesStage.Lost);
        Won = closed.Where(x => x.Stage == SalesStage.Won).Sum(x => x.Value);
        Prior = sales.Where(x => x.Stage == SalesStage.Won && x.Closed >= Start.AddDays(-days) && x.Closed < Start).Sum(x => x.Value);
        var pipeline = sales.Where(x => x.Open).ToList();
        Overdue = pipeline.Count(x => x.FollowUp < today);
        Stale = pipeline.Count(x => x.CloseDate < today);
        var due = pipeline.Where(x => x.CloseDate >= today && x.CloseDate <= Horizon).ToList();
        Open = due.Sum(x => x.Value);
        Forecast = due.Sum(x => x.Forecast);
        foreach (var forecast in new[] { false, true })
        {
            var first = forecast ? today : Start;
            for (var i = 0; i < 5; i++)
            {
                var from = first.AddDays(i * days / 5);
                var end = first.AddDays((i + 1) * days / 5 - 1);
                var amount = forecast ? due.Where(x => x.CloseDate >= from && x.CloseDate <= end).Sum(x => x.Forecast)
                    : closed.Where(x => x.Stage == SalesStage.Won && x.Closed >= from && x.Closed <= end).Sum(x => x.Value);
                Buckets.Add(new(from, end, amount, forecast));
            }
        }
    }

    // Keep numeric statements in the application. The model only advises on observed conditions.
    public string Summary()
    {
        static string Rand(decimal n) => "R" + n.ToString(n == decimal.Truncate(n) ? "N0" : "N2", System.Globalization.CultureInfo.InvariantCulture);
        var goal = Target is decimal target ? $" against a {Rand(target)} target" : "";
        static string Count(int n, string label) => $"{n} {label}{(n == 1 ? "" : "s")}";
        var flags = $"{Count(Overdue, "overdue follow-up")}, {Count(AtRisk, "campaign")} over budget and {Count(Pending, "pending approval")}.";
        return $"Won {Rand(Won)} in the last {Days} days{goal}. Weighted forecast for the next {Days} days is {Rand(Forecast)}. {flags}";
    }

    public object Signals() => new
    {
        trailingSales = Target == null ? "no target" : Won >= Target ? "target reached" : "below target",
        overdueFollowUps = Overdue > 0, pastDueCloseDates = Stale > 0, approvalsWaiting = Pending > 0,
        campaignOverruns = AtRisk > 0, deliveryNeedsVerification = Missing > 0,
        referralsWon = Partners.Any(x => x.Wins > 0), upcomingPipeline = Open > 0
    };

    public string Figures() => JsonSerializer.Serialize(new
    {
        todaySast = today, trailingDays = days, wonZar = Won, previousPeriodWonZar = Prior, wins = Wins, losses = Losses,
        targetZar = Target, nextDays = days, openDueZar = Open, weightedForecastZar = Forecast, overdueFollowUps = Overdue,
        pastCloseDate = Stale, campaigns = Campaigns.Count, lifetimeCampaignSpendZar = Spend, lifetimeLeads = Leads,
        lifetimeCampaignRoiPercent = Roi is decimal roi ? Math.Round(roi, 1) : (decimal?)null,
        overBudgetCampaigns = AtRisk, partnerReferredWins = Partners.Sum(p => p.Wins),
        partnerReferredWonZar = Partners.Sum(p => p.Revenue), pendingApprovals = Pending, deliveryIssues = Missing
    });
}

public sealed partial class ExecutiveDesk(TuesdayDbContext db, ITenantContext tenant, HermesExperts hermes)
{
    public static readonly Dictionary<string, string> Widgets = new()
    {
        ["performance"] = "Performance indicators", ["forecast"] = "Revenue outlook",
        ["actions"] = "Approvals", ["brief"] = "Management briefing", ["health"] = "Business health",
        ["campaigns"] = "Campaign performance", ["partners"] = "Partner performance", ["alerts"] = "Notifications"
    };
    public static bool Window(int days) => days is 30 or 90 or 365;
    private bool Admin => tenant.IsResolved && tenant.Role == TenantRole.Admin;
    public IQueryable<ExecutiveBrief> Briefs => db.Set<ExecutiveBrief>().Where(x => Admin && x.OwnerId == tenant.UserId);

    public async Task<ExecutiveLayout> LayoutAsync()
    {
        if (!Admin) throw new UnauthorizedAccessException();
        return await db.Set<ExecutiveLayout>().SingleOrDefaultAsync(x => x.OwnerId == tenant.UserId)
            ?? new ExecutiveLayout { TenantId = tenant.TenantId!.Value, OwnerId = tenant.UserId!.Value };
    }

    public async Task<bool> SaveAsync(int revision, string[] order, int days, decimal? target, TimeOnly? schedule)
    {
        if (!Admin || order.Length == 0 || order.Distinct().Count() != order.Length || !order.All(Widgets.ContainsKey) ||
            !Window(days) || target is <= 0 or > 999999999999m || target != null && decimal.Round(target.Value, 2) != target.Value)
            return false;
        var layout = await LayoutAsync();
        if (layout.Revision != revision || schedule != null && schedule != layout.DailyTime && !hermes.Ready) return false;
        if (revision == 0) db.Add(layout);
        layout.Widgets = string.Join(',', order);
        layout.Days = days;
        layout.Target = target;
        layout.DailyTime = schedule;
        layout.Advance(DateTimeOffset.UtcNow);
        layout.Revision++;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<ExecutiveReport> ReportAsync(int days, int? approvalPage = null)
    {
        if (!Admin) throw new UnauthorizedAccessException();
        if (!Window(days)) throw new ArgumentOutOfRangeException(nameof(days));
        var report = new ExecutiveReport(SalesBook.Today, days);
        var layout = await LayoutAsync();
        report.Target = layout.Days == days ? layout.Target : null;
        var since = report.Start.AddDays(-days);
        var deals = db.Set<Deal>().AsNoTracking();
        var sales = await deals.Where(d => d.Closed >= since || (d.Stage != SalesStage.Won && d.Stage != SalesStage.Lost))
            .Select(d => new SalesPoint(d.Stage, d.Closed, d.CloseDate, d.FollowUp, d.Value, d.PartnerId)).ToListAsync();
        report.Calculate(sales);

        var returns = await deals.Where(d => d.Stage == SalesStage.Won && d.CampaignId != null)
            .GroupBy(d => d.CampaignId!.Value)
            .Select(g => new { Id = g.Key, Revenue = g.Sum(x => x.Value), Wins = g.Count(),
                Complete = g.Count(x => x.DirectCost == null) == 0, Costs = g.Sum(x => x.DirectCost ?? 0m) })
            .ToDictionaryAsync(x => x.Id);
        var campaigns = await db.Set<Campaign>().AsNoTracking()
            .Where(c => c.Start <= report.Today && c.End >= report.Start).OrderByDescending(c => c.Spend)
            .Select(c => new { c.Id, c.Name, c.Spend, c.Budget, c.Leads, c.Clicks, c.Impressions }).ToListAsync();
        foreach (var c in campaigns)
        {
            var attribution = returns.GetValueOrDefault(c.Id);
            report.Campaigns.Add(new(c.Id, c.Name, c.Spend, c.Budget, c.Leads, c.Clicks, c.Impressions,
                attribution?.Revenue ?? 0, attribution?.Wins ?? 0, attribution?.Complete == false ? null : attribution?.Costs ?? 0));
        }
        report.AtRisk = report.Campaigns.Count(c => c.Spend > c.Budget);
        var referred = sales.Where(x => x.PartnerId != null && (x.Open || x.Closed >= report.Start && x.Closed <= report.Today))
            .ToLookup(x => x.PartnerId!.Value);
        var companies = await db.Set<PartnerCompany>().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name,
            Shared = db.Set<PartnerCampaign>().Count(p => p.PartnerId == x.Id) }).ToListAsync();
        foreach (var p in companies)
        {
            var wins = referred[p.Id].Where(d => d.Stage == SalesStage.Won).ToList();
            report.Partners.Add(new(p.Id, p.Name, p.Shared, wins.Count, referred[p.Id].Count(d => d.Stage == SalesStage.Lost),
                wins.Sum(d => d.Value), referred[p.Id].Where(d => d.Open).Sum(d => d.Value)));
        }
        var messages = db.Set<Delivery>().Where(x => x.State == DeliveryState.Review);
        var drafts = db.Set<ExpertTurn>().Where(x => x.OwnerId == tenant.UserId && x.State == DraftState.Review);
        var reviews = db.Set<Creative>().Where(x => x.State == CreativeState.Review && x.ReviewerId == null);
        report.PendingCreative = await reviews.CountAsync();
        report.PendingDrafts = await drafts.CountAsync();
        report.PendingPosts = await messages.CountAsync();
        if (approvalPage != null)
        {
            int skip = 20 * (Math.Clamp(approvalPage.Value, 1, 1000000) - 1);
            foreach (var c in await reviews.OrderBy(x => x.Day).ThenBy(x => x.Id).Select(x => new { x.Title, x.Id }).Skip(skip).Take(20).ToListAsync())
                report.Decisions.Add(new(c.Title, "Creative", $"/marketing?view=edit&id={c.Id}"));
            foreach (var d in await messages.OrderBy(x => x.Created).ThenBy(x => x.Id).Select(x => new { x.Id, x.Channel }).Skip(skip).Take(20).ToListAsync())
                report.Decisions.Add(new($"{d.Channel} delivery", "Outbox", $"/integrations?view=outbox&id={d.Id}"));
            foreach (var t in await drafts.OrderBy(x => x.Created).ThenBy(x => x.Id).Select(x => new { x.Id, x.Expert }).Skip(skip).Take(20).ToListAsync())
                report.Decisions.Add(new(t.Expert, "Expert", $"/experts?role={Uri.EscapeDataString(t.Expert)}&turn={t.Id}"));
        }
        var alerts = db.Notifications.AsNoTracking().Where(x => x.UserId == tenant.UserId && x.ReadAt == null);
        report.Unread = await alerts.CountAsync();
        report.Alerts = await alerts.OrderByDescending(x => x.CreatedAt).Take(8).ToListAsync();
        var timeout = DateTimeOffset.UtcNow.AddMinutes(-5);
        report.Missing = await db.Set<Delivery>().CountAsync(x => x.State == DeliveryState.Uncertain ||
            x.State == DeliveryState.Sending && x.Decided < timeout);
        report.Checks.Add(new("Follow-ups", $"{report.Overdue} overdue", "/sales?view=tasks", report.Overdue > 0));
        report.Checks.Add(new("Open deals", $"{report.Stale} past close date", "/sales", report.Stale > 0));
        report.Checks.Add(new("Campaign budgets", $"{report.AtRisk} over budget", "/marketing?view=campaigns", report.AtRisk > 0));
        report.Checks.Add(new("External delivery", $"{report.Missing} unconfirmed", "/integrations?view=outbox", report.Missing > 0));
        return report;
    }

    public async Task RunDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var layout = await db.Set<ExecutiveLayout>().SingleOrDefaultAsync(x => x.OwnerId == tenant.UserId, ct);
        if (layout?.NextDue == null || layout.NextDue > now) return;
        if (!Admin) layout.DailyTime = null;
        layout.Advance(now);
        await db.SaveChangesAsync(ct); // Claim this occurrence using the NextDue concurrency token.
        if (layout.DailyTime == null || (await CompanyControls.ReadAsync(db)).HoldBriefs || await GenerateAsync(layout.Days, true, ct)) return;
        db.Add(Notification.Create(layout.TenantId, layout.OwnerId, NotificationKind.Automation,
            "Management briefing unavailable", "Check Hermes and retry from the command centre.", "/executive"));
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> GenerateAsync(int days, bool scheduled, CancellationToken ct)
    {
        if (!Admin || !hermes.Ready || !Window(days)) return false;
        var report = await ReportAsync(days);
        var company = await CeoAsync(report);
        var figures = report.Figures();
        string body;
        try
        {
            var advice = await hermes.DraftAsync("Executive Assistant",
                "The financial summary is already written. Write two short, specific recommendations. Prioritise overdue customer follow-ups and overspent marketing campaigns when flagged. " +
                "Use only supplied conditions. Never invent expiring leads or approved deals. No recap, numbers, dates, deadlines, amounts, headings, assumptions or markdown. Under fifty words.",
                [], ct, new { business = report.Signals(), company.BehindRevenue, company.BehindPosts,
                    salesStalled = company.Stalled > 0, marketingDecline = company.Declining > 0,
                    overActivityBudget = company.EstimatedCost > company.Controls.Budget });
            if (System.Text.RegularExpressions.Regex.IsMatch(advice,
                @"[0-9$€£¥₹]|\b(ZAR|USD|EUR|GBP|dollars?|euros?|hours?|days?|weeks?|months?|deadlines?|tomorrow|yesterday)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
            body = report.Summary() + "\n\n" + company.Summary() + "\n\nHermes recommendations\n" + advice.Trim();
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException or HttpRequestException or OperationCanceledException or FormatException)
        { return false; }

        var brief = new ExecutiveBrief { OwnerId = tenant.UserId!.Value, TenantId = tenant.TenantId!.Value,
            Body = body, Days = days, Figures = figures, Scheduled = scheduled };
        db.Add(brief);
        if (scheduled)
            db.Add(Notification.Create(brief.TenantId, brief.OwnerId, NotificationKind.Automation,
                "Management briefing ready", "Review the latest figures in your command centre.", $"/executive?days={days}&brief={brief.Id}"));
        await db.SaveChangesAsync(ct);
        return true;
    }
}
