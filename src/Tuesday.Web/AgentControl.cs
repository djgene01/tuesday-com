using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed record Specialist(string Role, string Summary, string Mission, string Icon, string Tone);

public sealed class AgentSettings
{
    public string Mission { get; set; } = "";
    public string Knowledge { get; set; } = "";
    public Frequency Frequency { get; set; }
    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;
    public string Time { get; set; } = "08:00";
    public bool Campaigns { get; set; }
    public bool Pipeline { get; set; }
    public bool Copy { get; set; }
    public string Handoff { get; set; } = "";
    public int Revision { get; set; }

    public static AgentSettings From(AgentPlan plan) => new()
    {
        Mission = plan.Mission, Knowledge = plan.Knowledge, Frequency = plan.Frequency,
        Time = plan.Time.ToString("HH:mm"), Day = plan.Day, Campaigns = plan.Campaigns,
        Pipeline = plan.Pipeline, Copy = plan.Copy, Handoff = plan.Handoff, Revision = plan.Revision
    };
}

public sealed partial class ExpertDesk
{
    public const string Director = "Marketing Director";
    public static readonly Specialist[] Team =
    [
        new(Director, "Campaign strategy and specialist briefs",
            "Prioritise active campaigns, flag delivery risks and write a brief for the next creative task.",
            "M3 10v4h4l12 5V5L7 10H3m4 4 2 6h3l-2-5M22 10v4", "violet"),
        new(FinancialDirector.Role, "Monthly customer, opportunity and lead targets",
            FinancialDirector.Mission, "M3 20h18M6 16v-4m6 4V8m6 8V4", "teal"),
        new("Sales Director", "Overdue deals and next steps",
            "Rank open opportunities by urgency and value. Flag overdue follow-ups and propose a concrete next step for each.",
            "M3 18 10 11l4 4 7-9M15 6h6v6", "teal"),
        new("Social Media Manager", "Content calendars and captions",
            "Build a seven-day posting calendar with a channel, caption and call to action for each post.",
            "M4 5h16v15H4zM4 10h16M8 3v4m8-4v4M8 14h2m4 0h2M8 17h2", "blue"),
        new("Brand Guardian", "Copy reviews and brand consistency",
            "Check draft copy against my supplied brand guidelines. Quote any violations, explain the rule and suggest corrections. Flag missing guidance.",
            "M12 3 4 6v6q0 6 8 10 8-4 8-10V6zM8 12l3 3 5-6", "rose"),
        new("Executive Assistant", "Daily briefings and weekly reports",
            "Summarise priorities, decisions needed and upcoming deadlines. For weekly reports highlight performance, risks and the week ahead.",
            "M6 3h12v18H6zM9 8h6m-6 4h6m-6 4h3", "amber")
    ];
    public static readonly string[] Delegates = ["Sales Director", "Content editor", "SEO specialist", "Social strategist", "Campaign strategist"];
    private bool Internal => tenant.Role is TenantRole.Admin or TenantRole.Member;
    public IQueryable<AgentPlan> Plans => db.Set<AgentPlan>().Where(p => p.OwnerId == tenant.UserId && Internal);

    public async Task<bool> ConfigureAsync(string expert, AgentSettings input, bool run, bool preservePause = false)
    {
        if (!Internal || !Team.Any(x => x.Role == expert) || (run && !hermes.Ready)
            || string.IsNullOrWhiteSpace(input.Mission) || input.Mission.Length > 2000 || input.Knowledge?.Length > 3000
            || !Enum.IsDefined(input.Frequency) || !Enum.IsDefined(input.Day)
            || !TimeOnly.TryParseExact(input.Time, "HH:mm", out var time)
            || (!string.IsNullOrEmpty(input.Handoff) && (expert != Director || !Delegates.Contains(input.Handoff))))
            return false;

        var plan = await Plans.SingleOrDefaultAsync(x => x.Expert == expert);
        if ((plan?.Revision ?? 0) != input.Revision) return false;
        if (plan == null)
        {
            plan = new AgentPlan { TenantId = tenant.TenantId!.Value, OwnerId = tenant.UserId!.Value, Expert = expert };
            db.Add(plan);
        }
        plan.Mission = input.Mission.Trim();
        plan.Knowledge = input.Knowledge?.Trim() ?? "";
        plan.Frequency = input.Frequency;
        plan.Day = input.Day;
        plan.Time = time;
        plan.Campaigns = input.Campaigns;
        plan.Pipeline = input.Pipeline;
        plan.Copy = input.Copy;
        plan.Handoff = input.Handoff ?? "";
        if (!preservePause || run) plan.Paused = false;
        plan.Revision++;
        plan.Advance(DateTimeOffset.UtcNow);
        if (run) Queue(plan, "Manual");
        await RecordAsync(plan, "agent.configured");
        return true;
    }

    public async Task<bool> CommandAsync(string expert, int revision, string action)
    {
        if (!Internal) return false;
        var plan = await Plans.SingleOrDefaultAsync(x => x.Expert == expert);
        if (plan == null || plan.Revision != revision) return false;
        if (action == "run" && !plan.Paused && hermes.Ready)
        {
            if (await PendingAsync(plan)) return false;
            plan.Revision++; // A second simultaneous manual request must lose the concurrency check.
            Queue(plan, "Manual");
        }
        else if (action == (plan.Paused ? "resume" : "pause"))
        {
            plan.Paused = !plan.Paused;
            plan.Revision++;
            plan.Advance(DateTimeOffset.UtcNow);
        }
        else return false;
        await RecordAsync(plan, "agent." + action);
        return true;
    }

    private async Task RecordAsync(AgentPlan plan, string action)
    {
        db.AuditEntries.Add(AuditEntry.Record(plan.TenantId, plan.OwnerId, action,
            nameof(AgentPlan), plan.Id.ToString(), plan.Expert));
        await db.SaveChangesAsync();
    }

    private Task<bool> PendingAsync(AgentPlan plan) => Mine.AnyAsync(x => x.PlanId == plan.Id
        && x.PlanRevision == plan.Revision && (x.State == DraftState.Scheduled || x.State == DraftState.Running));

    public async Task ScheduleAsync(Guid id, DateTimeOffset now)
    {
        // Membership is freshly resolved by the dispatcher. Disable abandoned schedules.
        var plan = await db.Set<AgentPlan>().SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == tenant.UserId);
        if (plan == null || plan.Paused || !(plan.NextDue <= now)) return;
        if (!Internal)
        {
            plan.Paused = true;
            plan.Revision++;
        }
        else if (!(await CompanyControls.ReadAsync(db)).HoldPlans && !await PendingAsync(plan)) Queue(plan, plan.Frequency.ToString());
        plan.Advance(now);
        // NextDue and Revision are concurrency tokens. Queue and advance commit together.
        await db.SaveChangesAsync();
    }

    private void Queue(AgentPlan plan, string trigger, ExpertTurn? parent = null)
    {
        db.Add(new ExpertTurn
        {
            OwnerId = plan.OwnerId, TenantId = plan.TenantId, PlanId = plan.Id, PlanRevision = plan.Revision,
            Expert = parent == null ? plan.Expert : plan.Handoff, ParentId = parent?.Id,
            Brief = parent == null ? plan.Mission : plan.Handoff == "Sales Director" ?
                "Turn the marketing brief into a sales follow-up plan. Identify qualification questions and draft outreach for review. Never claim to have sent it." : "Produce the specialist deliverable requested in the Marketing Director’s brief.",
            State = DraftState.Scheduled, Trigger = trigger
        });
    }

    public static string ReviewLink(ExpertTurn turn) =>
        $"/experts?role={Uri.EscapeDataString(turn.Expert)}&turn={turn.Id}";

    private async Task<object?> InputsAsync(AgentPlan plan, ExpertTurn turn)
    {
        if (turn.ParentId != null)
        {
            if (plan.Expert != Director || plan.Handoff != turn.Expert || !Delegates.Contains(turn.Expert)) return null;
            var directorBrief = await Mine.Where(x => x.Id == turn.ParentId && x.ParentId == null &&
                x.PlanId == plan.Id && x.PlanRevision == plan.Revision && x.Expert == Director &&
                (x.State == DraftState.Review || x.State == DraftState.Published)).Select(x => x.Answer).SingleOrDefaultAsync();
            return directorBrief == null ? null : new { directorBrief };
        }
        if (turn.Expert != plan.Expert) return null;
        var today = SalesBook.Today;
        var data = new Dictionary<string, object>
        {
            ["todaySast"] = today, ["knowledge"] = plan.Knowledge,
            ["cadence"] = plan.Frequency.ToString(), ["currency"] = "ZAR"
        };
        if (plan.Expert == FinancialDirector.Role && tenant.Role == TenantRole.Admin)
        {
            var director = new FinancialDirector(db,tenant,new FreedomDesk(db,tenant,new CustomerDesk(db,tenant)));
            if (await director.Shared(default) is { } objectives) data["monthlyObjectives"] = objectives;
        }
        if (plan.Handoff.Length > 0) data["writeBriefFor"] = plan.Handoff;
        if (plan.Expert == "Executive Assistant")
            data["format"] = plan.Frequency == Frequency.Weekly || today.DayOfWeek == DayOfWeek.Monday
                ? "Weekly report plus today's priorities" : "Daily briefing";
        if (plan.Campaigns)
        {
            var campaigns = await db.Set<Campaign>().AsNoTracking().Where(c => c.End >= today.AddDays(-7))
                .OrderBy(c => c.End).ThenBy(c => c.Id).Take(12).ToArrayAsync();
            data["campaigns"] = campaigns.Select(c => new { c.Name, c.Start, c.End, budgetZar = c.Budget,
                spendZar = c.Spend, c.Impressions, c.Clicks, c.Leads });
            var automatic = await db.IntegrationSettings.Where(x => x.Provider.StartsWith("stats:")).Select(x => x.Provider).ToListAsync();
            var reports = new List<CampaignReport>();
            foreach (var group in campaigns.GroupBy(c => automatic.Any(key => key.StartsWith($"stats:{c.Id:N}:", StringComparison.Ordinal))))
                reports.AddRange(await CampaignIntelligence.ReportsAsync(db, group.ToArray(), today.AddDays(group.Key ? -4 : -1)));
            if (plan.Expert == Director && plan.Frequency == Frequency.Weekly)
            {
                var opportunities = new List<object>();
                foreach (var report in reports)
                {
                    var campaign = campaigns.Single(c => c.Id == report.Id);
                    var ideas = await MarketingDirector.IdeasAsync(db, campaign, report);
                    opportunities.Add(new { report.Name, recommendations = ideas.Where(x =>
                        x.Finding != "Insufficient data" || x.ExampleId != null)
                        .Select(x => new { x.Channel, x.Finding, x.Experiment, x.PublishAt, x.Timing }) });
                }
                data["followUpTestsSast"] = opportunities;
            }
            data["weeklyPerformance"] = reports.Select(r => new
            {
                r.Name, r.Through,
                signals = r.Signals.Where(x => x.Latest != null).Select(x => new
                    { x.Stream, x.Metric, x.Recent, x.Previous, x.Recommendation }),
                sales = plan.Pipeline ? new { r.Wins, r.PriorWins, r.RevenueZar, r.PriorRevenueZar } : null
            });
            data["performanceGuidance"] = "Compare each reporting week through the indicated date to the prior week. Missing data is unknown. For supported declines draft a revised headline, CTA and measurable test for review. Never change schedules.";
        }
        if (plan.Pipeline)
        {
            if (plan.Expert == "Sales Director")
            {
                var sales = await SalesDirector.Report(db,plan.Campaigns);
                data["salesBriefing"] = new
                {
                    sales.Open, sales.Due, sales.Stalled, sales.Pipeline, sales.Weighted, sales.PastClose, sales.Forecast,
                    attribution = sales.Campaigns.Take(10),
                    priorities = sales.Priorities.Take(10).Select(x => new { x.Name,x.Score,x.Qualification,
                        x.QuietDays,x.Stalled,x.Suggested,x.Action })
                };
            }
            var deals = await db.Set<Deal>().Where(d => d.Stage != SalesStage.Won && d.Stage != SalesStage.Lost)
                .OrderBy(d => d.FollowUp ?? d.CloseDate).ThenByDescending(d => d.Value).Take(20)
                .Select(d => new { d.Name, d.Stage, d.Value, d.FollowUp, d.CloseDate }).ToListAsync();
            data["openDeals"] = deals.Select(d => new { d.Name, stage = d.Stage.ToString(), valueZar = d.Value, d.FollowUp,
                d.CloseDate, overdueFollowUp = d.FollowUp < today, overdueClose = d.CloseDate < today });
        }
        if (plan.Copy)
            data["unpublishedCopy"] = await db.Set<Creative>().Where(c => c.State != CreativeState.Published)
                .OrderByDescending(c => c.Day).ThenBy(c => c.Id).Take(6)
                .Select(c => new { c.Title, c.Channel, c.Day, excerpt = c.Copy.Substring(0, Math.Min(1000, c.Copy.Length)) }).ToListAsync();
        return data;
    }

    private async Task PrepareAgentAsync(ExpertTurn turn)
    {
        var plan = await Plans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == turn.PlanId &&
            !p.Paused && p.Revision == turn.PlanRevision);
        var context = plan == null || !hermes.Ready ? null : await InputsAsync(plan, turn);
        if (context == null || plan == null)
        {
            turn.State = DraftState.Dismissed;
            turn.Outcome = "Settings, access or parent draft changed, or Hermes is unavailable.";
            return;
        }

        var financial = plan.Pipeline || plan.Campaigns;
        var answer = await hermes.DraftAsync(turn.Expert, turn.Brief, [], default, context, financial, useKnowledge: turn.ParentId == null && plan.Expert != FinancialDirector.Role);
        // Never silently relabel a model-generated amount as rand.
        if (financial && System.Text.RegularExpressions.Regex.IsMatch(answer,
            @"[$€£¥₹]|\b(?:USD|EUR|GBP|AUD|CAD|dollars?|euros?|pounds?)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            turn.State = DraftState.Failed;
            turn.Outcome = "The draft used a foreign currency for a ZAR brief. Check your instructions and run again.";
            return;
        }
        if (!await Plans.AnyAsync(p => p.Id == plan.Id && !p.Paused && p.Revision == plan.Revision))
        {
            turn.State = DraftState.Dismissed;
            turn.Outcome = "Settings changed during this run.";
            return;
        }
        turn.Answer = answer;
        turn.State = DraftState.Review;
        if (turn.ParentId == null && plan.Expert == Director && Delegates.Contains(plan.Handoff))
            Queue(plan, "Delegated", turn);

        db.Notifications.Add(Notification.Create(turn.TenantId, turn.OwnerId, NotificationKind.Automation,
            $"{turn.Expert} · ready for review", "Open your private draft to review or dismiss it.", ReviewLink(turn)));
    }
}
