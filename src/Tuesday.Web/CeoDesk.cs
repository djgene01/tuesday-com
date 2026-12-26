using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record CompanyControls(decimal? Revenue = null, int? Posts = null, decimal? TextRate = null,
    decimal? ImageRate = null, decimal? Budget = null, bool HoldPlans = false,
    bool HoldFollowUps = false, bool HoldBriefs = false, int Revision = 0)
{
    public const string Key = "Executive.Controls";
    public static async Task<CompanyControls> ReadAsync(TuesdayDbContext db)
    {
        var row = await db.IntegrationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == Key);
        return row == null ? new() : JsonSerializer.Deserialize<CompanyControls>(row.ProtectedData)! with { Revision = row.Revision };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Revenue is not (<= 0 or > 999999999999m) && Posts is not (<= 0 or > 1000000)
        && Budget is not (<= 0 or > 999999999999m) && TextRate is not (< 0 or > 1000000)
        && ImageRate is not (< 0 or > 1000000) && new[] { Revenue, Budget, TextRate, ImageRate }
            .All(v => v == null || decimal.Round(v.Value,2) == v);
}

public sealed record ActivityRow(string Kind, int Completed, int Failed, int Waiting);
public sealed record Intervention(string Title, string Action, string Url);
public sealed record CeoReport(DateOnly Today, CompanyControls Controls, decimal Revenue, int Posts, int Scheduled,
    int Stalled, int Declining, int ActivePlans, bool PublishingPaused, decimal? EstimatedCost,
    ActivityRow[] Activity, ActivityRow[] ByRole, List<Intervention> Risks)
{
    public static string Count(int n, string label) => $"{n} {label}{(n == 1 ? "" : "s")}";
    public bool BehindRevenue => Behind(Revenue,Controls.Revenue);
    public bool BehindPosts => Behind(Posts,Controls.Posts);
    private bool Behind(decimal value, decimal? target) =>
        target.HasValue && value * DateTime.DaysInMonth(Today.Year,Today.Month) < target.Value * (Today.Day - 1);
    public string Summary()
    {
        var cost = EstimatedCost is decimal estimate ? $" Estimated activity cost R{estimate:N2}." : "";
        var focus = string.Join(" ", Risks.Take(3).Select(x => x.Action + "."));
        return $"Month to date · R{Revenue:N2} won · {Posts} accepted social posts. " +
            $"{Count(Stalled,"stalled deal")} and {Count(Declining,"declining campaign channel")}.{cost}" +
            (focus.Length > 0 ? " " + focus : "");
    }
}

public sealed partial class ExecutiveDesk
{
    public async Task<bool> SetControlsAsync(CompanyControls input)
    {
        if (!Admin || !input.Valid) return false;
        var row = await db.IntegrationSettings.SingleOrDefaultAsync(x => x.Provider == CompanyControls.Key);
        if ((row?.Revision ?? 0) != input.Revision) return false;
        if (row == null)
        {
            row = new IntegrationSetting { TenantId = tenant.TenantId!.Value, Provider = CompanyControls.Key, ProtectedData = "" };
            db.Add(row);
        }
        row.Revision++;
        row.ProtectedData = JsonSerializer.Serialize(input with { Revision = row.Revision });
        row.Updated = DateTimeOffset.UtcNow;
        db.Add(AuditEntry.Record(row.TenantId, tenant.UserId, "executive.controls", "Integration",row.Provider,
            $"revision={row.Revision}, plansPaused={input.HoldPlans}, followUpsPaused={input.HoldFollowUps}, briefsPaused={input.HoldBriefs}"));
        await db.SaveChangesAsync();
        return true;
    }

    internal async Task<(decimal? Cost, ActivityRow[] Activity, ActivityRow[] ByRole)> UsageAsync(
        CompanyControls controls, DateTimeOffset start, DateTimeOffset now)
    {
        if (!Admin) throw new UnauthorizedAccessException();
        var texts = db.Set<ExpertTurn>().Where(x => x.Started >= start && x.Started <= now);
        var visuals = db.Set<MarketingVisual>().Where(x => x.Started >= start && x.Started <= now);
        var grouped = await texts.GroupBy(x => x.Expert).Select(g => new
        {
            Role = g.Key, Completed = g.Count(x => x.Answer != null), Failed = g.Count(x => x.State == DraftState.Failed || x.State == DraftState.Retried)
        }).ToListAsync();
        var byRole = grouped.GroupBy(g => HermesExperts.Roles.ContainsKey(g.Role) ? g.Role : "Custom experts")
            .Select(g => new ActivityRow(g.Key,g.Sum(x => x.Completed),g.Sum(x => x.Failed),0))
            .OrderByDescending(x => x.Completed).ToArray();
        var attempts = await db.AuditEntries.CountAsync(x => x.Action == "growth.attempt" && x.CreatedAt >= start && x.CreatedAt <= now);
        var runs = byRole.Sum(x => x.Completed);
        var executions = await db.AuditEntries.CountAsync(x => x.Action == "execution.attempt" && x.CreatedAt >= start && x.CreatedAt <= now);
        var reviews = await db.AuditEntries.CountAsync(x => x.Action == "orchestrator.attempt" && x.CreatedAt >= start && x.CreatedAt <= now);
        var images = await visuals.CountAsync(x => x.State == VisualState.Ready);
        var briefs = await db.Set<ExecutiveBrief>().CountAsync(x => x.Created >= start && x.Created <= now);
        ActivityRow[] activity = [
            new("Expert drafts", runs, byRole.Sum(x => x.Failed),
                await db.Set<ExpertTurn>().CountAsync(x => x.State == DraftState.Scheduled || x.State == DraftState.Running)),
            new("Image jobs", images, await visuals.CountAsync(x => x.State == VisualState.Failed),
                await db.Set<MarketingVisual>().CountAsync(x => x.State == VisualState.Queued || x.State == VisualState.Generating)),
            new("Execution drafts", executions, 0, 0),
            new("Orchestrator attempts", reviews, 0, 0),
            new("Growth attempts", attempts, 0, 0),
            new("Executive briefs", briefs, 0, 0)
        ];
        decimal? cost = controls.TextRate == null && controls.ImageRate == null ? null :
            (runs + briefs + attempts + reviews + executions == 0 ? 0m : (runs + briefs + attempts + reviews + executions) * controls.TextRate) + (images == 0 ? 0m : images * controls.ImageRate);
        return (cost, activity, byRole);
    }

    public async Task<CeoReport> CeoAsync(ExecutiveReport report)
    {
        if (!Admin) throw new UnauthorizedAccessException();
        var controls = await CompanyControls.ReadAsync(db);
        var today = SalesBook.Today;
        var first = new DateOnly(today.Year,today.Month,1);
        var start = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(2)).ToUniversalTime();
        var now = DateTimeOffset.UtcNow;
        var revenue = await db.Set<Deal>().Where(x => x.Stage == SalesStage.Won && x.Closed >= first && x.Closed <= today)
            .SumAsync(x => x.Value);
        var deliveries = db.Set<Delivery>().AsNoTracking();
        var posts = await deliveries.CountAsync(x => x.State == DeliveryState.Accepted &&
            (x.Channel == Channel.Facebook || x.Channel == Channel.LinkedIn || x.Channel == Channel.Instagram)
            && x.Decided >= start && x.Decided <= now);
        var scheduled = await deliveries.CountAsync(x => x.State == DeliveryState.Scheduled);
        var paused = await deliveries.CountAsync(x => x.State == DeliveryState.Paused);
        var plans = await db.Set<AgentPlan>().CountAsync(x => !x.Paused && x.Frequency != Frequency.Manual);
        var usage = await UsageAsync(controls, start, now);
        var (cost, activity, byRole) = usage;
        var sales = await SalesDirector.Report(db,false);
        var days = await db.Set<CampaignDay>().AsNoTracking().Where(x => x.Day >= today.AddDays(-17) && x.Day < today)
            .ToListAsync();
        var auto = (await db.IntegrationSettings.Where(x => x.Provider.StartsWith("stats:")).Select(x => x.Provider)
            .ToListAsync()).Select(x => x[..Math.Min(x.Length,39)]).ToHashSet();
        var declining = 0;
        Guid? affected = null;
        foreach (var series in days.GroupBy(x => (x.CampaignId,x.Stream)))
        {
            var through = today.AddDays(auto.Contains($"stats:{series.Key.CampaignId:N}:") ? -4 : -1);
            var rows = series.Where(x => x.Day <= through && x.Day > through.AddDays(-14)).ToList();
            if (!AnalyticsCollection.Declined(CampaignIntelligence.Compare(series.Key.Stream,rows,through),rows)) continue;
            declining++;
            affected ??= series.Key.CampaignId;
        }
        var risks = new List<Intervention>();
        var result = new CeoReport(today,controls,revenue,posts,scheduled,sales.Stalled,declining,plans,
            (await new PublishingAccess(db,tenant).PauseAsync()).Paused,cost,activity,byRole,risks);
        if (report.Missing > 0) risks.Add(new("Unconfirmed deliveries · " + report.Missing,"Verify destinations before retrying","/integrations?view=outbox"));
        if (paused > 0) risks.Add(new(CeoReport.Count(paused,"paused post"),"Check account access and reschedule deliberately","/integrations?view=outbox&upcoming=true"));
        if (sales.Stalled > 0) risks.Add(new(CeoReport.Count(sales.Stalled,"stalled deal"),"Confirm next steps with the sales team","/sales/director?view=risk"));
        if (sales.Due > 0) risks.Add(new(CeoReport.Count(sales.Due,"follow-up") + " due","Review today’s sales priorities","/sales/director"));
        if (declining > 0) risks.Add(new(CeoReport.Count(declining,"declining campaign channel"),"Review channel changes and test a new approach",$"/marketing?view=intelligence&id={affected}"));
        if (report.AtRisk > 0) risks.Add(new(CeoReport.Count(report.AtRisk,"campaign") + " over budget","Review campaign spend","/marketing?view=campaigns"));
        if (result.BehindRevenue) risks.Add(new("Revenue below monthly pace","Review near-term opportunities","/sales?view=forecast"));
        if (result.BehindPosts) risks.Add(new("Social posts below monthly pace","Check upcoming publication slots","/marketing"));
        if (cost > controls.Budget) risks.Add(new("Estimated activity cost over budget","Review recurring plans","/agents"));
        if (activity.Sum(x => x.Failed) > 0) risks.Add(new("Failed agent activity","Check agent runs and image jobs","/executive/operations"));
        return result;
    }
}
