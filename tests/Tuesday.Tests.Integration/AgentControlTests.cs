using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class AgentControlTests : IDisposable
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly Guid owner = Guid.NewGuid();
    private readonly TenantContext caller = new();
    private readonly TuesdayDbContext db;
    private readonly Recorder recorder = new();
    private readonly HttpClient http;
    private readonly ExpertDesk desk;
    private readonly DbContextOptions<TuesdayDbContext> options;
    private readonly HermesExperts hermes;

    public AgentControlTests()
    {
        caller.Resolve(tenant, owner, TenantRole.Member);
        options = new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        db = new TuesdayDbContext(options, caller);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{tenant}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{tenant}:ApiKey"] = "fixture"
        }).Build();
        http = new HttpClient(recorder);
        hermes = new HermesExperts(http, config, caller, knowledge: new KnowledgeDesk(db,caller));
        desk = new ExpertDesk(db, caller, hermes, new WorkspaceQueries(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinancialDirectorReceivesOnlyOptedInCounts(bool share)
    {
        caller.Resolve(tenant,owner,TenantRole.Admin);
        var freedom = new FreedomDesk(db,caller,new CustomerDesk(db,caller));
        Assert.Null(await freedom.Save(new(12345,0,0,0,0,0,0,0),default));
        var director = new FinancialDirector(db,caller,freedom);
        var deadline = SalesBook.Today.AddMonths(12);
        var input = new SalesAssumptions(new DateOnly(deadline.Year,deadline.Month,1),500,100,50,20,25,share,0);
        Assert.Null(await director.Save(input,default));
        Assert.NotNull(await director.Save(input,default));
        Assert.True(await desk.ConfigureAsync(FinancialDirector.Role,new AgentSettings { Mission = "Build a sales plan" },true));
        await desk.RunDueAsync((await desk.Mine.SingleAsync()).Id);
        var prompt = Assert.Single(recorder.Calls);
        using var envelope = System.Text.Json.JsonDocument.Parse(prompt);
        var content = envelope.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var payload = System.Text.Json.JsonDocument.Parse(content);
        var context = payload.RootElement.GetProperty("conversation");
        Assert.Equal(share,context.TryGetProperty("monthlyObjectives",out var counts));
        if (share) Assert.Equal(60,counts.GetProperty("Leads").GetInt32());
        Assert.DoesNotContain("12345",prompt);
        Assert.DoesNotContain("Qualification",prompt);
        Assert.Empty(db.Set<Delivery>());
        if (share)
        {
            Assert.Equal(new MonthlyObjectives(12,33,3,12,60),await director.Shared(default));
            Assert.Null(await director.Save(input with { Revision = 1, Share = false },default));
            Assert.Null(await director.Shared(default));
        }
    }

    [Fact]
    public async Task HermesUsesOnlyApprovedReferencesForTheRightProductAndRole()
    {
        var library = new KnowledgeDesk(db,caller);
        caller.Resolve(tenant,owner,TenantRole.Admin);
        foreach (var name in new[] { "ApprovedFact","DraftFact","ManualFact","OtherProduct" })
        {
            var input = new KnowledgeEntry { Kind = "Feature", Title = name, Body = "Feature", AgentUse = name != "ManualFact",
                Product = name == "OtherProduct" ? "Unrelated" : "Studio" };
            Assert.Null((await library.SaveAsync(null,input,name == "DraftFact" ? "draft" : "approve")).Error);
        }
        await hermes.DraftAsync("Content editor","Write about Studio",[],default);
        var prompt = Assert.Single(recorder.Calls);
        Assert.Contains("ApprovedFact",prompt);
        Assert.DoesNotContain("DraftFact",prompt);
        Assert.DoesNotContain("OtherProduct",prompt);
        Assert.DoesNotContain("ManualFact",prompt);
        await hermes.DraftAsync("Executive Assistant","Studio",[],default);
        Assert.DoesNotContain("ApprovedFact",recorder.Calls.Last());
        await hermes.DraftAsync("Sales Director","Studio",[],default,useKnowledge:false);
        Assert.DoesNotContain("ApprovedFact",recorder.Calls.Last());
    }

    [Fact]
    public async Task CapturingALessonPreservesReportingGapsAndRequiresASave()
    {
        var c = new Campaign { TenantId = tenant, Name = "Studio" };
        db.Add(c);
        await db.SaveChangesAsync();
        var library = new KnowledgeDesk(db,caller);
        var lesson = await library.LessonAsync(c.Id);
        Assert.Contains("No channel data",lesson!.Body);
        Assert.Empty(await library.Visible.ToListAsync());
        Assert.False(lesson.AgentUse);
    }

    [Fact]
    public async Task CompanyHoldSkipsRecurringPlansAndSalesReceivesOnlyTheHandoff()
    {
        caller.Resolve(tenant,owner,TenantRole.Admin);
        var controls = new ExecutiveDesk(db,caller,hermes);
        Assert.True(await controls.SetControlsAsync(new(HoldPlans:true)));
        var input = new AgentSettings { Mission = "Plan", Knowledge = "PrivateContext", Frequency = Frequency.Daily, Handoff = "Sales Director" };
        Assert.True(await desk.ConfigureAsync(ExpertDesk.Director,input,false));
        var plan = await desk.Plans.SingleAsync();
        var due = plan.NextDue!.Value;
        await desk.ScheduleAsync(plan.Id,due);
        Assert.Empty(desk.Mine);
        Assert.Equal(due.AddDays(1),plan.NextDue);
        Assert.True(await controls.SetControlsAsync(new(Revision:1)));
        await desk.ScheduleAsync(plan.Id,due.AddDays(1));
        var parent = await desk.Mine.SingleAsync();
        await desk.RunDueAsync(parent.Id);
        var child = await desk.Mine.SingleAsync(t => t.ParentId == parent.Id);
        Assert.Equal("Sales Director",child.Expert);
        await desk.RunDueAsync(child.Id);
        Assert.Contains("DraftResult",recorder.Calls.Last());
        Assert.DoesNotContain("PrivateContext",recorder.Calls.Last());
        Assert.Equal(DraftState.Review,child.State);
        Assert.Empty(db.Set<Delivery>());
    }

    [Fact]
    public async Task SalesEmailIsPersonalisedPrivateAndQueuedOnlyOnce()
    {
        var company = new Company { TenantId = tenant, Name = "Studio" };
        var contact = new Contact { TenantId = tenant, CompanyId = company.Id, Name = "Leila", Email = "leila@example.com" };
        var deal = new Deal { TenantId = tenant, CompanyId = company.Id, ContactId = contact.Id, Name = "Onboarding",
            NextStep = "ConfidentialHint", Value = 12345, CloseDate = SalesBook.Today.AddDays(5) };
        db.AddRange(company,contact,deal);
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            [$"Integrations:Tenants:{tenant}:Gmail:Account"] = "sales@example.com"
        }).Build();
        var outbox = new IntegrationDesk(db,caller,new ChannelGateway(http,config,caller));
        Assert.NotNull(await outbox.SalesDraftAsync(deal.Id,1,Channel.Gmail,hermes,default));
        Assert.Null(await outbox.SalesDraftAsync(deal.Id,0,Channel.Gmail,hermes,default));
        Assert.NotNull(await outbox.SalesDraftAsync(deal.Id,0,Channel.Gmail,hermes,default));
        var request = Assert.Single(recorder.Calls);
        Assert.Contains("Leila",request);
        Assert.DoesNotContain("ConfidentialHint",request);
        Assert.DoesNotContain(contact.Email,request);
        Assert.DoesNotContain("12345",request);
        var job = await outbox.Outbox.SingleAsync();
        Assert.Equal(DeliveryState.Review,job.State);
        Assert.Equal(contact.Email,job.Recipient);
        Assert.Equal("DraftResult",job.Body);
    }

    [Fact]
    public async Task SalesBriefingObservesCampaignScope()
    {
        db.AddRange(new Campaign { TenantId = tenant, Name = "PrivateCampaign" },
            new Deal { TenantId = tenant, Name = "DueDeal", FollowUp = SalesBook.Today, CloseDate = SalesBook.Today });
        await db.SaveChangesAsync();
        var input = new AgentSettings { Mission = SalesDirector.Mission, Frequency = Frequency.Daily, Pipeline = true };
        Assert.True(await desk.ConfigureAsync("Sales Director",input,true));
        var turn = await desk.Mine.SingleAsync();
        await desk.RunDueAsync(turn.Id);
        var prompt = Assert.Single(recorder.Calls);
        Assert.Contains("salesBriefing",prompt);
        Assert.Contains("DueDeal",prompt);
        Assert.DoesNotContain("PrivateCampaign",prompt);
    }

    [Fact]
    public async Task DirectorDraftUsesCampaignEvidenceAndCannotReuseAnOccupiedSlot()
    {
        var today = SalesBook.Today;
        var campaign = new Campaign { TenantId = tenant, Name = "Studio", Brief = "Workshop", Start = today, End = today.AddDays(3) };
        db.Add(campaign);
        db.Add(new Creative { TenantId = tenant, CampaignId = campaign.Id, Day = today.AddDays(1), Channel = "Facebook" });
        db.Add(new Delivery { TenantId = tenant, Channel = Channel.Facebook, State = DeliveryState.Paused,
            ScheduledAt = new DateTimeOffset(today.AddDays(2).ToDateTime(new TimeOnly(0,30)),TimeSpan.FromHours(2)).ToUniversalTime() });
        await db.SaveChangesAsync();
        var plan = await MarketingDirector.PlanAsync(db,campaign.Id);
        var slot = plan!.Ideas.Single(x => x.Channel == "Facebook");
        Assert.Equal($"{today.AddDays(3):yyyy-MM-dd}T09:00", slot.PublishAt);
        Assert.Equal("Insufficient data",slot.Finding);
        var marketing = new MarketingDesk(db,caller);
        var visuals = new VisualDesk(db,caller,hermes,null!);
        var result = await MarketingDirector.PrepareAsync(db,marketing,hermes,visuals,campaign.Id,0,"Facebook",slot.PublishAt!,false,default);
        Assert.Null(result.Error);
        Assert.Contains("Workshop",Assert.Single(recorder.Calls));
        var draft = await db.Set<Creative>().SingleAsync(x => x.Id == result.Draft!.Id);
        Assert.Equal(CreativeState.Draft,draft.State);
        Assert.Equal("DraftResult",draft.Copy);
        Assert.Equal(DeliveryState.Paused,(await db.Set<Delivery>().SingleAsync()).State);
        var repeat = await MarketingDirector.PrepareAsync(db,marketing,hermes,visuals,campaign.Id,0,"Facebook",slot.PublishAt!,false,default);
        Assert.NotNull(repeat.Error);
        Assert.Single(recorder.Calls);
    }

    [Fact]
    public void DirectorRequiresHistoryForWeekdayAndNeverInfersAnOptimalHour()
    {
        var end = SalesBook.Today.AddDays(-1);
        var days = Enumerable.Range(0,35).Select(n => new CampaignDay { Stream = "Facebook", Source = "Page",
            Day = end.AddDays(-n), Volume = 200, Responses = n % 7 == 0 ? 60 : 10 }).ToList();
        var signal = CampaignIntelligence.Compare("Facebook",days,end);
        var idea = MarketingDirector.Analyse(signal,days,end,end.AddDays(1),end.AddDays(7),[],null);
        Assert.Equal($"{end.AddDays(7):yyyy-MM-dd}T09:00",idea.PublishAt);
        Assert.Contains("test hour",idea.Timing);
        days[0].Source = "Different";
        idea = MarketingDirector.Analyse(signal,days,end,end.AddDays(1),end.AddDays(7),[],null);
        Assert.Equal("Insufficient data",idea.Finding);
        Assert.Contains("First available",idea.Timing);
    }

    [Fact]
    public async Task WeeklyDirectorBriefKeepsUnsharedCopyPrivate()
    {
        var campaign = new Campaign { TenantId = tenant, Name = "Campaign", Start = SalesBook.Today.AddDays(-21),
            End = SalesBook.Today.AddDays(14) };
        db.Add(campaign);
        db.Add(new Creative { TenantId = tenant, CampaignId = campaign.Id, Copy = "PrivateCaption" });
        for (int n=1;n<=14;n++)
            db.Add(new CampaignDay { TenantId = tenant, CampaignId = campaign.Id, Stream = "Facebook", Source = "Page",
                Day = SalesBook.Today.AddDays(-n), Volume = 200, Responses = n <= 7 ? 5 : 12 });
        await db.SaveChangesAsync();
        var input = new AgentSettings { Mission = MarketingDirector.Mission, Frequency = Frequency.Weekly, Campaigns = true };
        Assert.True(await desk.ConfigureAsync(ExpertDesk.Director,input,true));
        var turn = await desk.Mine.SingleAsync();
        await desk.RunDueAsync(turn.Id);
        var prompt = Assert.Single(recorder.Calls);
        Assert.Contains("followUpTestsSast",prompt);
        Assert.Contains("Decline",prompt);
        Assert.DoesNotContain("PrivateCaption",prompt);
        Assert.Equal(DraftState.Review,turn.State);
    }

    [Fact]
    public async Task WeeklyScheduleAdvancesOnceAndSkipsMissedSlots()
    {
        var input = new AgentSettings { Mission = "Report", Frequency = Frequency.Weekly, Time = "00:30" };
        Assert.True(await desk.ConfigureAsync("Executive Assistant", input, false));
        var plan = await desk.Plans.SingleAsync();
        var next = plan.NextDue!.Value;
        Assert.Equal(DayOfWeek.Sunday, next.DayOfWeek);
        Assert.Equal(new TimeSpan(22, 30, 0), next.TimeOfDay);

        await using var concurrent = new TuesdayDbContext(options, caller);
        var other = new ExpertDesk(concurrent, caller, hermes, new WorkspaceQueries(concurrent));
        await other.Plans.LoadAsync();
        await desk.ScheduleAsync(plan.Id, next.AddSeconds(-1));
        Assert.Empty(await desk.Mine.ToListAsync());
        await desk.ScheduleAsync(plan.Id, next.AddDays(16));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.ScheduleAsync(plan.Id, next.AddDays(16)));
        await desk.ScheduleAsync(plan.Id, next.AddDays(16));
        Assert.Equal(next.AddDays(21), plan.NextDue);
        var turn = await desk.Mine.SingleAsync();
        await desk.RunDueAsync(turn.Id);
        await desk.RunDueAsync(turn.Id);
        Assert.Contains("Weekly report", Assert.Single(recorder.Calls));
        Assert.Equal(DraftState.Review, turn.State);
    }

    [Fact]
    public async Task OnlyOptedInDataReachesDirectorAndOnlyTheDraftReachesDelegate()
    {
        db.AddRange(new Campaign { TenantId = tenant, Name = "VisibleCampaign", End = SalesBook.Today },
            new Deal { TenantId = tenant, Name = "HiddenDeal" },
            new Creative { TenantId = tenant, Copy = "HiddenCopy" },
            new ExpertTurn { TenantId = tenant, OwnerId = owner, Expert = ExpertDesk.Director,
                Brief = "HiddenChat", Answer = "PrivateAnswer", State = DraftState.Review });
        await db.SaveChangesAsync();
        var input = new AgentSettings { Mission = "Coordinate", Knowledge = "PrivateRule", Campaigns = true, Handoff = "SEO specialist" };
        Assert.False(await desk.ConfigureAsync("Brand Guardian", input, true));
        Assert.True(await desk.ConfigureAsync(ExpertDesk.Director, input, true));
        var main = await desk.Mine.SingleAsync(t => t.PlanId != null);
        await desk.RunDueAsync(main.Id);
        var prompt = Assert.Single(recorder.Calls);
        Assert.Contains("VisibleCampaign", prompt);
        Assert.Contains("PrivateRule", prompt);
        Assert.DoesNotContain("Hidden", prompt);
        var child = await desk.Mine.SingleAsync(t => t.ParentId == main.Id);
        Assert.Equal("SEO specialist", child.Expert);
        await desk.RunDueAsync(child.Id);
        Assert.Contains("DraftResult", recorder.Calls.Last());
        Assert.DoesNotContain("PrivateRule", recorder.Calls.Last());
        Assert.DoesNotContain("VisibleCampaign", recorder.Calls.Last());
        Assert.Equal(2, await db.Notifications.CountAsync(n => n.UserId == owner));
        Assert.Equal(2, await desk.Mine.CountAsync(t => t.PlanId != null && t.State == DraftState.Review));
        Assert.Empty(await db.Items.ToListAsync());
        await desk.SubmitAsync(child.Expert, "Unrelated question", "", null);
        Assert.DoesNotContain("DraftResult", recorder.Calls.Last());
    }

    [Fact]
    public async Task PermissionChangesAndPauseInvalidateQueuedWork()
    {
        var input = new AgentSettings { Mission = "Review", Copy = true, Frequency = Frequency.Daily };
        Assert.True(await desk.ConfigureAsync("Brand Guardian", input, true));
        var plan = await desk.Plans.SingleAsync();
        var first = await desk.Mine.SingleAsync();
        input.Revision = plan.Revision;
        input.Copy = false;
        Assert.True(await desk.ConfigureAsync(plan.Expert, input, true));
        Assert.False(await desk.ConfigureAsync(plan.Expert, input, true));
        await desk.RunDueAsync(first.Id);
        Assert.Equal(DraftState.Dismissed, first.State);
        Assert.True(await desk.CommandAsync(plan.Expert, plan.Revision, "pause"));
        Assert.Null(plan.NextDue);
        Assert.False(await desk.CommandAsync(plan.Expert, plan.Revision, "run"));
        Assert.True(await desk.CommandAsync(plan.Expert, plan.Revision, "resume"));
        var second = await desk.Mine.SingleAsync(t => t.Id != first.Id);
        await desk.RunDueAsync(second.Id);
        Assert.Equal(DraftState.Dismissed, second.State);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task PlansArePrivateAndMembershipLossPreventsInference()
    {
        var input = new AgentSettings { Mission = "Report", Frequency = Frequency.Daily };
        Assert.True(await desk.ConfigureAsync("Sales Director", input, true));
        var plan = await desk.Plans.SingleAsync();
        var turn = await desk.Mine.SingleAsync();
        caller.Resolve(Guid.NewGuid(), owner, TenantRole.Admin);
        Assert.Empty(await desk.Plans.ToListAsync());
        caller.Resolve(tenant, Guid.NewGuid(), TenantRole.Member);
        Assert.Empty(await desk.Plans.ToListAsync());
        Assert.False(await desk.CommandAsync(plan.Expert, plan.Revision, "run"));
        caller.Resolve(tenant, owner, TenantRole.Guest);
        Assert.Empty(await desk.Plans.ToListAsync());
        Assert.False(await desk.ConfigureAsync(plan.Expert, input, true));
        await desk.RunDueAsync(turn.Id);
        await desk.ScheduleAsync(plan.Id, plan.NextDue!.Value);
        Assert.True(plan.Paused);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task SalesUsesOpenDealsWithoutNotesOrContacts()
    {
        var closed = new Deal { TenantId = tenant, Name = "ClosedDeal" };
        closed.SaveStage(SalesStage.Won, SalesBook.Today);
        db.AddRange(closed, new Deal { TenantId = tenant, Name = "OpenDeal",
            FollowUp = SalesBook.Today.AddDays(-1), NextStep = "PrivateNote" });
        await db.SaveChangesAsync();
        var input = new AgentSettings { Mission = "Flag overdue", Pipeline = true };
        Assert.True(await desk.ConfigureAsync("Sales Director", input, true));
        await desk.RunDueAsync((await desk.Mine.SingleAsync()).Id);
        var prompt = Assert.Single(recorder.Calls);
        Assert.Contains("OpenDeal", prompt);
        Assert.Contains("overdueFollowUp", prompt);
        Assert.DoesNotContain("ClosedDeal", prompt);
        Assert.DoesNotContain("PrivateNote", prompt);
    }

    [Fact]
    public async Task ForeignCurrencyInCampaignResultsStopsReviewAndDelegation()
    {
        recorder.Output = "Budget of $24k";
        var input = new AgentSettings { Mission = "Plan", Campaigns = true, Handoff = "Content editor" };
        Assert.True(await desk.ConfigureAsync(ExpertDesk.Director, input, true));
        var turn = await desk.Mine.SingleAsync();
        await desk.RunDueAsync(turn.Id);
        Assert.Equal(DraftState.Failed, turn.State);
        Assert.Null(turn.Answer);
        Assert.Contains("ZAR", turn.Outcome);
        Assert.Single(await desk.Mine.ToListAsync());
        Assert.Empty(await db.Notifications.ToListAsync());
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public string Output { get; set; } = "DraftResult";
        public List<string> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage { Content = new StringContent("""{"data":[]}""") };
            Calls.Add(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage { Content = System.Net.Http.Json.JsonContent.Create(new { choices = new[] { new { message = new { content = Output } } } }) };
        }
    }

    private OperationsDesk Recovery(TuesdayDbContext context) =>
        new(context, caller, new ExecutiveDesk(context, caller, hermes), hermes,
            null!, new WorkerPulses(), null!, null!, null!, null!);

    [Fact]
    public void WorkerHeartbeatSeparatesInitialPollingFromDelayedLoops()
    {
        var pulses = new WorkerPulses();
        var pulse = pulses.Register("Test",TimeSpan.FromSeconds(30));
        Assert.Equal("Starting", Assert.Single(pulses.Read(DateTimeOffset.UtcNow)).State);
        pulse.Tick();
        Assert.Equal("Polling", Assert.Single(pulses.Read(DateTimeOffset.UtcNow)).State);
        Assert.Equal("Delayed", Assert.Single(pulses.Read(DateTimeOffset.UtcNow.AddMinutes(4))).State);
    }

    [Fact]
    public async Task RecoveryIsPrivateSingleUseAndRechecksControlsAtDispatch()
    {
        var job = new ExpertTurn { TenantId = tenant, OwnerId = owner, Expert = "Sales Director", Brief = "Private",
            State = DraftState.Failed, Started = DateTimeOffset.UtcNow };
        db.Add(job);
        await db.SaveChangesAsync();
        var ops = Recovery(db);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ops.Retry(job.Id,true,default));
        caller.Resolve(tenant,Guid.NewGuid(),TenantRole.Admin);
        Assert.Null((await ops.Retry(job.Id,true,default)).Id);
        caller.Resolve(tenant,owner,TenantRole.Admin);
        Assert.Null((await ops.Retry(job.Id,false,default)).Id);
        var ceo = new ExecutiveDesk(db,caller,hermes);
        Assert.True(await ceo.SetControlsAsync(new(TextRate:5,Budget:4)));
        Assert.Null((await ops.Retry(job.Id,true,default)).Id);
        Assert.True(await ceo.SetControlsAsync(new(TextRate:5,Budget:7,Revision:1)));
        var next = (await ops.Retry(job.Id,true,default)).Id;
        Assert.NotNull(next);
        Assert.Null((await ops.Retry(job.Id,true,default)).Id);
        Assert.Equal(DraftState.Retried, job.State);
        Assert.Single(db.AuditEntries.Where(x => x.Action == "operations.retry"));
        Assert.True(await ceo.SetControlsAsync(new(HoldPlans:true,Revision:2)));
        await desk.RunDueAsync(next.Value);
        Assert.Equal(DraftState.Dismissed,(await desk.Mine.SingleAsync(x => x.Id == next)).State);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task RecoveryCannotReplayHandoffsRetriesOrSupersededPlans()
    {
        caller.Resolve(tenant,owner,TenantRole.Admin);
        var plan = new AgentPlan { TenantId = tenant, OwnerId = owner, Expert = ExpertDesk.Director, Revision = 2 };
        db.Add(plan);
        foreach (var type in new[] { "Recovery", "Delegated", "Old plan" })
        {
            var job = new ExpertTurn { TenantId = tenant, OwnerId = owner, Expert = plan.Expert,
                Brief = "Private", State = DraftState.Failed, Started = DateTimeOffset.UtcNow,
                PlanId = type == "Old plan" ? plan.Id : null, PlanRevision = 1,
                ParentId = type == "Delegated" ? Guid.NewGuid() : null, Trigger = type };
            db.Add(job);
            await db.SaveChangesAsync();
            Assert.Null((await Recovery(db).Retry(job.Id,true,default)).Id);
        }
        Assert.Empty(await desk.Mine.Where(x => x.State == DraftState.Scheduled).ToListAsync());
    }

    public void Dispose()
    {
        db.Dispose();
        http.Dispose();
    }
}
