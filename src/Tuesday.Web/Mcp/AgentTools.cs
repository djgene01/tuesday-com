using Microsoft.EntityFrameworkCore;
using Tuesday.Domain.Workspaces;

namespace Tuesday.Web.Mcp;

public sealed partial class MainAgent
{
    private ExpertDesk Experts => Get<ExpertDesk>();
    private HermesExperts Hermes => Get<HermesExperts>();

    private void AgentTools()
    {
        Add("list_agents", "Discover all your built-in and custom agents, model assignments, plan status and separate profile/plan revisions. Add agent for full settings.", false, Agents,
            S("agent", 60));
        Add("list_models", "List selectable Hermes model IDs and provider status. Copy the exact ID into save_agent.", false, async a =>
        {
            var catalog = await Hermes.CatalogAsync(ct) ?? throw new ToolException("Managed Hermes unavailable. Check /agents/hermes.");
            return new
            {
                catalog.DefaultModel,
                nous = catalog.Connected,
                chatGPT = catalog.CodexConnected,
                Hermes.Ready,
                models = catalog.Models.Where(m => m.Contains(a.Term, StringComparison.OrdinalIgnoreCase))
            };
        }, Search);
        Add("save_agent", "Create or update your private Hermes profile or assign a model to a built-in. Use profileRevision as revision. New custom agents need instructions. Changes affect future runs.", true, async a =>
        {
            var catalog = await Hermes.CatalogAsync(ct) ?? throw new ToolException("Managed Hermes unavailable.");
            var name = a.Text("agent");
            var profile = catalog.Agents.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            name = profile?.Name ?? HermesExperts.Roles.Keys.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            var model = a.Text("model", profile?.Model ?? catalog.DefaultModel);
            Check(await Hermes.SaveProfileAsync(name, model, a.Text("instructions", profile?.Instructions ?? ""), a.Int("revision"), ct),
                "Check the name, model and profileRevision with list_agents and list_models. Built-ins use fixed instructions.");
            return new { agent = name, model, profileRevision = a.Int("revision") + 1, link = "/agents/hermes?edit=" + Uri.EscapeDataString(name) };
        }, Agent, Revision, S("model", 180), S("instructions", 1800));
        var planned = Choice("agent", ExpertDesk.Team.Select(t => t.Role).ToArray(), true);
        Add("configure_plan", "Create or patch a recurring expert plan using planRevision as revision. Defaults to Manual and no data access. Opt in to company context only with permission. Daily/Weekly may incur charges. Times are SAST.", true, ConfigurePlan,
            planned, Revision, S("mission", 2000), S("knowledge", 3000), Choice("frequency", Enum.GetNames<Frequency>()),
            Choice("day", Enum.GetNames<DayOfWeek>()), Time, Flag("campaigns"), Flag("pipeline"), Flag("copy"),
            Choice("handoff", ["", .. ExpertDesk.Delegates]));
        Add("control_plan", "Run, pause or resume a configured specialist with its saved permissions. Use planRevision as revision. Run consumes provider capacity and queues a draft.", true, async a =>
        {
            var name = a.Text("agent");
            var action = a.Text("action");
            Check(await Experts.CommandAsync(name, a.Int("revision"), action),
                "Check the current plan revision, paused state, outstanding runs and provider readiness.");
            return new
            {
                agent = name,
                action,
                planRevision = a.Int("revision") + 1,
                runId = db.ChangeTracker.Entries<ExpertTurn>().SingleOrDefault()?.Entity.Id
            };
        }, planned, Revision, Choice("action", ["run", "pause", "resume"], true));
        Add("brief_agent", "Queue one private draft for any named agent using the supplied brief and its recent conversation. May consume credits. For configured plan inputs use control_plan. Poll get_run after 30 seconds. Use generate_image separately for artwork.", true, async a =>
        {
            var name = a.Text("agent");
            var due = DateTimeOffset.UtcNow.AddSeconds(2);
            if (a.Has("due_utc"))
            {
                string raw = a.Text("due_utc");
                Check(DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out due) && raw.EndsWith('Z') && raw.Contains('T'),
                    "Use a future UTC time such as 2027-01-10T12:00:00Z.");
            }
            Check(await Experts.SubmitAsync(name, a.Text("brief"), a.Text("guidance"), due),
                "Check exact agent name, provider readiness and future delivery time.");
            var turn = db.ChangeTracker.Entries<ExpertTurn>().Single().Entity;
            return new { runId = turn.Id, turn.State, turn.Due, next = "tuesday_get_run" };
        }, Agent, S("brief", 2000, true), S("guidance", 3000), S("due_utc", 40));
        Add("list_runs", "Private agent history and review queue, newest first. Filter by exact name or state. Use get_run for the answer.", false, async a =>
        {
            var q = Experts.Mine.AsNoTracking();
            var name = a.Text("agent");
            if (name.Length > 0) q = q.Where(x => x.Expert == name);
            if (a.Has("state"))
            {
                var state = Enum.Parse<DraftState>(a.Text("state"));
                q = q.Where(x => x.State == state);
            }
            return a.Page(await q.OrderByDescending(x => x.Created).ThenBy(x => x.Id).Skip(a.Skip).Take(a.Limit + 1)
                .Select(x => new { runId = x.Id, agent = x.Expert, x.State, x.Due, x.Created, x.Trigger, x.ParentId, x.Outcome }).ToListAsync(ct));
        }, S("agent", 60), Choice("state", Enum.GetNames<DraftState>()), Take, Offset);
        Add("get_run", "Read one private run, result and portal review link.", false, async a =>
        {
            var id = a.Key("run_id");
            var run = await Experts.Mine.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ToolException("Run unavailable.");
            return new
            {
                runId = id,
                agent = run.Expert,
                run.State,
                run.Due,
                run.Brief,
                run.Answer,
                run.Outcome,
                run.ParentId,
                review = run.PlanId == null ? ExpertDesk.ReviewLink(run) : "/agents?view=review"
            };
        }, Id("run_id"));
        Add("dismiss_run", "Cancel a queued run or dismiss a draft awaiting review. Cannot recall running work.", true, async a =>
        {
            var id = a.Key("run_id");
            Check(await Experts.DecideAsync(id, true, Guid.Empty, "", ""), "Run unavailable or already processed.");
            return new { runId = id, state = "Dismissed" };
        }, Id("run_id"));
    }

    private async Task<object> Agents(Args a)
    {
        var catalog = await Hermes.CatalogAsync(ct);
        var profiles = catalog?.Agents ?? [];
        var plans = await Experts.Plans.AsNoTracking().ToDictionaryAsync(x => x.Expert, ct);
        var names = HermesExperts.Roles.Keys.Union(profiles.Select(p => p.Name));
        var detail = a.Text("agent");
        var agents = names.Where(n => detail == "" || n.Equals(detail, StringComparison.OrdinalIgnoreCase)).Select(name =>
        {
            var profile = profiles.FirstOrDefault(p => p.Name == name);
            var specialist = ExpertDesk.Team.FirstOrDefault(t => t.Role == name);
            var plan = plans.GetValueOrDefault(name);
            return new
            {
                agent = name,
                custom = !HermesExperts.Roles.ContainsKey(name),
                model = profile?.Model ?? catalog?.DefaultModel,
                profileRevision = profile?.Revision ?? 0,
                supportsPlan = specialist != null,
                planRevision = plan?.Revision ?? 0,
                plan?.Paused,
                plan?.Frequency,
                plan?.NextDue,
                instructions = detail == "" ? null : profile is { Instructions.Length: > 0 } ? profile.Instructions : HermesExperts.Roles.GetValueOrDefault(name),
                settings = detail == "" || plan == null ? null : AgentSettings.From(plan)
            };
        }).ToList();
        return new
        {
            agents,
            Hermes.Ready,
            managed = Hermes.Managed,
            catalogueAvailable = catalog != null,
            note = catalog == null ? "Only built-ins visible. Check the managed bridge for custom agents." : null
        };
    }

    private async Task<object> ConfigurePlan(Args a)
    {
        string name = a.Text("agent");
        var plan = await Experts.Plans.SingleOrDefaultAsync(p => p.Expert == name, ct);
        var input = plan == null ? new AgentSettings { Mission = ExpertDesk.Team.Single(t => t.Role == name).Mission } : AgentSettings.From(plan);
        input.Revision = a.Int("revision");
        input.Mission = a.Text("mission", input.Mission);
        input.Knowledge = a.Text("knowledge", input.Knowledge);
        input.Frequency = Enum.Parse<Frequency>(a.Text("frequency", input.Frequency.ToString()));
        input.Day = Enum.Parse<DayOfWeek>(a.Text("day", input.Day.ToString()));
        input.Time = a.Text("time", input.Time);
        input.Campaigns = a.Bool("campaigns", input.Campaigns);
        input.Pipeline = a.Bool("pipeline", input.Pipeline);
        input.Copy = a.Bool("copy", input.Copy);
        input.Handoff = a.Text("handoff", input.Handoff);
        Check(await Experts.ConfigureAsync(name, input, false, preservePause: true), "Check planRevision and mission. Only Marketing Director can delegate.");
        var saved = await Experts.Plans.SingleAsync(p => p.Expert == name, ct);
        return new { agent = name, planRevision = saved.Revision, saved.NextDue, saved.Frequency, saved.Paused };
    }
}
