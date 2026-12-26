using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class OperationsRecoveryTests : IDisposable
{
    private readonly Guid tenant = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext caller = new();
    private readonly SqliteConnection sql = new("Data Source=:memory:");
    private readonly TuesdayDbContext db;
    private readonly Gateway gateway = new();
    private readonly HttpClient client;
    private readonly ExpertDesk drafts;
    private readonly OperationsDesk ops;
    private readonly ExecutiveDesk executive;
    private readonly IntegrationSetting policy;

    public OperationsRecoveryTests()
    {
        caller.Resolve(tenant, owner, TenantRole.Admin);
        sql.Open();
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>().UseSqlite(sql).Options, caller);
        db.Database.EnsureCreated();
        client = new HttpClient(gateway);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{tenant}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{tenant}:ApiKey"] = "fixture"
        }).Build();
        var hermes = new HermesExperts(client, config, caller);
        drafts = new ExpertDesk(db, caller, hermes, new WorkspaceQueries(db));
        executive = new ExecutiveDesk(db, caller, hermes);
        ops = new OperationsDesk(db, caller, executive, hermes, null!, new WorkerPulses(), null!, null!, null!, null!);
        policy = new IntegrationSetting { TenantId = tenant, Provider = $"ops:p:{owner:N}", Revision = 1,
            ProtectedData = Settings(1, DateTimeOffset.UtcNow.AddHours(-1)) };
        db.AddRange(policy, Membership.Create(tenant, owner, TenantRole.Admin));
    }

    private static string Settings(int limit, DateTimeOffset since) =>
        JsonSerializer.Serialize(new OperationsPolicy(DailyLimit: limit, EnabledSince: since));

    private async Task<ExpertTurn> Fail(string expert = "Sales Director", string trigger = "Daily", string handoff = "")
    {
        var plan = new AgentPlan { TenantId = tenant, OwnerId = owner, Expert = expert, Revision = 1,
            Frequency = Frequency.Daily, Handoff = handoff, Mission = "Test mission" };
        var job = new ExpertTurn { TenantId = tenant, OwnerId = owner, Expert = expert, Brief = plan.Mission,
            State = DraftState.Scheduled, Trigger = trigger, PlanId = plan.Id, PlanRevision = plan.Revision,
            Created = DateTimeOffset.UtcNow.AddMinutes(-12) };
        db.AddRange(plan, job);
        await db.SaveChangesAsync();
        await drafts.RunDueAsync(job.Id);
        Assert.Equal(DraftState.Failed, job.State);
        job.Started = DateTimeOffset.UtcNow.AddMinutes(-10);
        await db.SaveChangesAsync();
        return job;
    }

    [Fact]
    public async Task ExplicitRateLimitProducesOnePrivateReviewAndDurableReservation()
    {
        var job = await Fail();
        Assert.Equal(1, await ops.RecoverAsync(3, default));
        Assert.Equal(DraftState.Retried, job.State);
        var next = await drafts.Mine.SingleAsync(x => x.Trigger == "AutoRecovery");
        var notice = await db.Notifications.SingleAsync();
        Assert.Equal(owner, notice.UserId);
        Assert.DoesNotContain(job.Brief, notice.Body);
        Assert.Equal(next.Id.ToString(), (await db.AuditEntries.SingleAsync(x => x.Action == "operations.autoretry")).Detail);
        gateway.Status = HttpStatusCode.OK;
        await drafts.RunDueAsync(next.Id);
        Assert.Equal(DraftState.Review, next.State);
        // Age the first retry past the cooldown. Only today's persisted limit can block the second plan.
        db.Entry(next).Property(x => x.Created).CurrentValue = DateTimeOffset.UtcNow.AddMinutes(-6);
        gateway.Status = HttpStatusCode.TooManyRequests;
        await Fail("Brand Guardian");
        db.ChangeTracker.Clear();
        Assert.Equal(1, await OperationsDesk.RecoveriesToday(db, owner, default));
        Assert.Equal(0, await ops.RecoverAsync(3, default));
        Assert.Equal(3, gateway.Attempts);
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task OptInActivationCutoffAndRevocationAreEnforcedBeforeDispatch()
    {
        await Fail();
        policy.ProtectedData = Settings(0, DateTimeOffset.MinValue);
        await db.SaveChangesAsync();
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        policy.ProtectedData = Settings(1, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        policy.ProtectedData = Settings(1, DateTimeOffset.UtcNow.AddHours(-1));
        await db.SaveChangesAsync();
        Assert.Equal(1, await ops.RecoverAsync(1, default));
        var next = await drafts.Mine.SingleAsync(x => x.Trigger == "AutoRecovery");
        policy.ProtectedData = Settings(0, DateTimeOffset.MinValue);
        await db.SaveChangesAsync();
        await drafts.RunDueAsync(next.Id);
        Assert.Equal(DraftState.Dismissed, next.State);
        Assert.Equal(1, gateway.Attempts);
    }

    [Fact]
    public async Task NeverReplaysManualAmbiguousOrDelegatedWork()
    {
        await Fail(trigger: "Manual");
        await Fail(ExpertDesk.Director, handoff: "Sales Director");
        gateway.Status = HttpStatusCode.GatewayTimeout;
        await Fail("Social Media Manager");
        gateway.Status = HttpStatusCode.Forbidden;
        await Fail("Brand Guardian");
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        Assert.Equal(0, await OperationsDesk.RecoveriesToday(db, owner, default));
        Assert.Empty(db.Notifications);
    }

    [Fact]
    public async Task CooldownPausesBudgetAndExistingPlanRevisionStillApply()
    {
        var job = await Fail();
        job.Started = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        job.Started = DateTimeOffset.UtcNow.AddMinutes(-10);
        Assert.True(await executive.SetControlsAsync(new(HoldPlans: true)));
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        Assert.True(await executive.SetControlsAsync(new(TextRate: 2, Budget: 1, Revision: 1)));
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        (await drafts.Plans.SingleAsync()).Revision++;
        Assert.True(await executive.SetControlsAsync(new(Revision: 2)));
        Assert.Equal(0, await ops.RecoverAsync(1, default));
        Assert.Empty(db.Notifications);
    }

    private sealed class Gateway : HttpMessageHandler
    {
        public int Attempts;
        public HttpStatusCode Status = HttpStatusCode.TooManyRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { data = Array.Empty<object>() }) });
            Attempts++;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = "Draft" } } } })
            });
        }
    }

    public void Dispose()
    {
        db.Dispose();
        sql.Dispose();
        client.Dispose();
    }
}
