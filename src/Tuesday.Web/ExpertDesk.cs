using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Auditing;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Items;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Web;

public sealed partial class ExpertDesk(TuesdayDbContext db, ITenantContext tenant, HermesExperts hermes, WorkspaceQueries boards)
{
    public IQueryable<ExpertTurn> Mine => db.Set<ExpertTurn>().Where(x => x.OwnerId == tenant.UserId);

    public async Task<bool> SubmitAsync(string expert, string brief, string guidance, DateTimeOffset? due)
    {
        if (!hermes.Ready || (!HermesExperts.Roles.ContainsKey(expert) &&
            (await hermes.CatalogAsync())?.Agents.Any(x => x.Name == expert) != true) || string.IsNullOrWhiteSpace(brief)
            || brief.Length > 2000 || guidance.Length > 3000 || due <= DateTimeOffset.UtcNow) return false;

        var turn = new ExpertTurn
        {
            TenantId = tenant.TenantId!.Value, OwnerId = tenant.UserId!.Value,
            Expert = expert, Brief = brief, Guidance = guidance, Due = due ?? DateTimeOffset.UtcNow,
            State = due == null ? DraftState.Running : DraftState.Scheduled,
            Started = due == null ? DateTimeOffset.UtcNow : null
        };
        db.Add(turn);
        await db.SaveChangesAsync();
        if (due == null) await GenerateAsync(turn);
        return true;
    }

    public async Task RunDueAsync(Guid id)
    {
        var turn = await Mine.SingleOrDefaultAsync(x => x.Id == id);
        if (turn == null || turn.Due > DateTimeOffset.UtcNow) return;
        if (turn.State == DraftState.Running && turn.Started < DateTimeOffset.UtcNow.AddMinutes(-10))
        {
            turn.Outcome = "Run timed out.";
            turn.State = DraftState.Failed;
            await db.SaveChangesAsync();
            return;
        }
        if (turn.State != DraftState.Scheduled) return;
        if (turn.Trigger is "Recovery" or OperationsDesk.Automatic)
        {
            // Consent, access and cost limits can change while the draft waits for the worker.
            var controls = await CompanyControls.ReadAsync(db);
            var blocked = tenant.Role != TenantRole.Admin || controls.HoldPlans || controls.HoldBriefs || !hermes.Ready;
            if (!blocked && turn.Trigger == OperationsDesk.Automatic)
                blocked = !await OperationsDesk.CanDispatchAutomatic(db, turn, default);
            if (!blocked && controls.Budget.HasValue)
            {
                var usage = await new ExecutiveDesk(db, tenant, hermes).UsageAsync(controls,
                    OperationsDesk.MonthStart(SalesBook.Today), DateTimeOffset.UtcNow);
                var handoff = turn.PlanId != null && await Plans.AnyAsync(p => p.Id == turn.PlanId && p.Handoff != "");
                blocked = OperationsDesk.BudgetIssue(controls, usage.Cost, handoff ? 2 : 1) != null;
            }
            if (blocked)
            {
                turn.State = DraftState.Dismissed;
                turn.Outcome = "Recovery stopped. Check recovery settings, admin access, Hermes, CEO pauses and budget.";
                await db.SaveChangesAsync();
                return;
            }
        }
        turn.Started = DateTimeOffset.UtcNow;
        turn.State = DraftState.Running;
        await db.SaveChangesAsync(); // State concurrency token claims the job across replicas.
        await GenerateAsync(turn);
    }

    private async Task GenerateAsync(ExpertTurn turn)
    {
        try
        {
            if (turn.PlanId != null) await PrepareAgentAsync(turn);
            else
            {
                var history = await Mine.Where(x => x.PlanId == null && x.Expert == turn.Expert &&
                    (x.State == DraftState.Review || x.State == DraftState.Published))
                    .OrderByDescending(x => x.Created).Take(4).Select(x => new { x.Brief, x.Answer }).ToListAsync();
                history.Reverse();
                turn.Answer = await hermes.DraftAsync(turn.Expert, turn.Brief, [], default,
                    new { turn.Guidance, history });
                turn.State = DraftState.Review;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            turn.State = DraftState.Failed;
            // A rate-limit rejection is explicit. Timeouts and other failures may have consumed model allowance.
            turn.Outcome = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }
                ? OperationsDesk.RateLimited
                : "Hermes could not produce a draft. Check the gateway and tool policy, then retry.";
        }
        await db.SaveChangesAsync();
    }

    public async Task<bool> DecideAsync(Guid id, bool dismiss, Guid boardId, string title, string text)
    {
        if (tenant.Role is not (TenantRole.Admin or TenantRole.Member)) return false;
        var turn = await Mine.SingleOrDefaultAsync(x => x.Id == id);
        if (turn == null || turn.State is not (DraftState.Scheduled or DraftState.Review)) return false;
        if (dismiss) turn.State = DraftState.Dismissed;
        else
        {
            if (turn.State != DraftState.Review || string.IsNullOrWhiteSpace(title) || title.Length > 200
                || string.IsNullOrWhiteSpace(text) || text.Length > 10000) return false;
            var board = await boards.FindBoardAsync(boardId, turn.OwnerId, tenant.Role.Value);
            if (board is not { CanEdit: true } || board.Type == BoardType.Shareable ||
                await db.BoardGrants.AnyAsync(g => g.BoardId == boardId)) return false;
            var group = await db.ItemGroups.Where(g => g.BoardId == boardId).OrderBy(g => g.Position).FirstOrDefaultAsync();
            if (group == null) return false;
            var html = System.Net.WebUtility.HtmlEncode(text).Replace("\n", "<br>");
            if (html.Length > Update.MaxBodyLength) return false;
            var pos = await db.Items.Where(i => i.GroupId == group.Id).MaxAsync(i => (int?)i.Position) ?? -1;
            var item = Item.Create(turn.TenantId, boardId, group.Id, title, pos + 1);
            db.Items.Add(item);
            db.Updates.Add(Update.Create(turn.TenantId, boardId, item.Id, turn.OwnerId, html, text));
            db.AuditEntries.Add(AuditEntry.Record(turn.TenantId, turn.OwnerId, "expert.published",
                nameof(Item), item.Id.ToString(), turn.Id.ToString()));
            turn.PublishedBoard = boardId;
            turn.Answer = text;
            turn.State = DraftState.Published;
        }
        await db.SaveChangesAsync();
        return true;
    }
}

public sealed class DraftWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<DraftWorker> log, WorkerPulses pulses) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        var pulse = pulses.Register("Expert drafts", timer.Period);
        while (await timer.WaitForNextTickAsync(token))
        {
            pulse.Tick();
            foreach (var section in config.GetSection("Hermes:Tenants").GetChildren())
            {
                if (!Guid.TryParse(section.Key, out var tenant)) continue;
                try { await PollAsync(tenant, token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    log.LogWarning("Expert queue check failed for {Tenant}: {Error}", tenant, ex.GetType().Name);
                }
            }
        }
    }

    private async Task PollAsync(Guid tenant, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TuesdayDbContext>();
        var now = DateTimeOffset.UtcNow;
        // Only the dispatcher reads across owner boundaries. Resolve fresh membership for each job.
        var plans = await db.Set<AgentPlan>().IgnoreQueryFilters()
            .Where(p => p.TenantId == tenant && !p.Paused && p.NextDue <= now)
            .OrderBy(p => p.NextDue).Take(25).Select(p => new { p.Id, p.OwnerId }).ToListAsync(token);
        foreach (var plan in plans) await DispatchAsync(plan.Id, plan.OwnerId, true);
        var jobs = await db.Set<ExpertTurn>().IgnoreQueryFilters().Where(x => x.TenantId == tenant &&
            ((x.State == DraftState.Scheduled && x.Due <= now) ||
             (x.State == DraftState.Running && x.Started < now.AddMinutes(-10))))
            .OrderBy(x => x.Due).Take(10).Select(x => new { x.Id, x.OwnerId }).ToListAsync(token);
        foreach (var job in jobs) await DispatchAsync(job.Id, job.OwnerId, false);

        var briefings = await db.Set<ExecutiveLayout>().IgnoreQueryFilters()
            .Where(x => x.TenantId == tenant && x.NextDue <= now)
            .OrderBy(x => x.NextDue).Take(5).Select(x => x.OwnerId).ToListAsync(token);
        foreach (var owner in briefings) await DispatchAsync(null, owner, false);

        async Task DispatchAsync(Guid? id, Guid owner, bool schedule)
        {
            await using var task = scopes.CreateAsyncScope();
            var services = task.ServiceProvider;
            var context = services.GetRequiredService<TuesdayDbContext>();
            var role = await context.Memberships.IgnoreQueryFilters()
                .Where(m => m.TenantId == tenant && m.UserId == owner)
                .Select(m => (TenantRole?)m.Role).SingleOrDefaultAsync(token);
            services.GetRequiredService<ITenantContextSetter>().Resolve(tenant, owner, role ?? TenantRole.Guest);
            try
            {
                if (id == null)
                {
                    await services.GetRequiredService<ExecutiveDesk>().RunDueAsync(now, token);
                    return;
                }
                var desk = services.GetRequiredService<ExpertDesk>();
                if (schedule) await desk.ScheduleAsync(id.Value, now);
                else await desk.RunDueAsync(id.Value);
            }
            catch (DbUpdateConcurrencyException) { /* Another replica claimed or cancelled this job. */ }
        }
    }
}
