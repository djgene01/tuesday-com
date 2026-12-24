using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class ExecutiveTests : IDisposable
{
    private readonly Guid tenant = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext caller = new();
    private readonly TuesdayDbContext db;
    private readonly DbContextOptions<TuesdayDbContext> options;
    private readonly ExecutiveDesk desk;
    private readonly FakeModel model = new();
    private readonly HttpClient client;
    private readonly HermesExperts hermes;
    private readonly DateOnly today = SalesBook.Today;

    public ExecutiveTests()
    {
        caller.Resolve(tenant, owner, TenantRole.Admin);
        options = new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        db = new TuesdayDbContext(options, caller);
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Hermes:Tenants:{tenant}:Endpoint"] = "http://localhost:8642/v1/chat/completions",
            [$"Hermes:Tenants:{tenant}:ApiKey"] = "fixture"
        }).Build();
        client = new HttpClient(model);
        hermes = new HermesExperts(client, settings, caller);
        desk = new ExecutiveDesk(db, caller, hermes);
    }

    private Deal Add(SalesStage stage, int offset, decimal value)
    {
        var deal = new Deal { TenantId = tenant, Name = "Private opportunity", CloseDate = today.AddDays(offset), Value = value };
        deal.SaveStage(stage, deal.CloseDate);
        db.Add(deal);
        return deal;
    }

    [Fact]
    public async Task CompanyControlsAreRevisionCheckedAndTenantBound()
    {
        Assert.False(await desk.SetControlsAsync(new(Revenue: -1)));
        Assert.True(await desk.SetControlsAsync(new(Revenue: 50000,Posts: 10,HoldBriefs:true)));
        Assert.False(await desk.SetControlsAsync(new(Revenue: 70000)));
        caller.Resolve(tenant,Guid.NewGuid(),TenantRole.Admin);
        Assert.Equal(50000,(await CompanyControls.ReadAsync(db)).Revenue);
        caller.Resolve(tenant,owner,TenantRole.Member);
        Assert.False(await desk.SetControlsAsync(new(Revision:1)));
        caller.Resolve(Guid.NewGuid(),owner,TenantRole.Admin);
        Assert.Equal(new CompanyControls(),await CompanyControls.ReadAsync(db));
    }

    [Fact]
    public async Task MonthlyResultsExcludeMailAndPrivateAgentText()
    {
        Add(SalesStage.Won,0,3500);
        Add(SalesStage.Won,-40,1000);
        db.AddRange(new Delivery { TenantId = tenant, Channel = Channel.Gmail, Decided = DateTimeOffset.UtcNow, State = DeliveryState.Accepted },
            new Delivery { TenantId = tenant, Channel = Channel.LinkedIn, Decided = DateTimeOffset.UtcNow, State = DeliveryState.Accepted },
            new ExpertTurn { TenantId = tenant, Expert = "PrivateRole", OwnerId = Guid.NewGuid(), Brief = "Secret", Answer = "Hidden",
                Started = DateTimeOffset.UtcNow, State = DraftState.Review },
            new MarketingVisual { TenantId = tenant, Agent = "Test", Prompt = "Secret", Shape = "square", Quality = "medium",
                Started = DateTimeOffset.UtcNow, State = VisualState.Ready });
        await db.SaveChangesAsync();
        Assert.True(await desk.SetControlsAsync(new(TextRate:2,ImageRate:7,Budget:5)));
        var result = await desk.CeoAsync(await desk.ReportAsync(30));
        Assert.Equal(3500,result.Revenue);
        Assert.Equal(1,result.Posts);
        Assert.Equal(9,result.EstimatedCost);
        Assert.Contains(result.Risks,r => r.Title.Contains("cost"));
        Assert.DoesNotContain("Secret",System.Text.Json.JsonSerializer.Serialize(result));
        Assert.True(await desk.SetControlsAsync(new(TextRate:2,Revision:1)));
        Assert.Null((await desk.CeoAsync(await desk.ReportAsync(30))).EstimatedCost);
    }

    [Fact]
    public async Task BriefPauseSkipsOccurrenceAndPreservesSchedule()
    {
        Assert.True(await desk.SetControlsAsync(new(HoldBriefs:true)));
        Assert.True(await desk.SaveAsync(0,["brief"],30,null,new TimeOnly(7,30)));
        var due = (await desk.LayoutAsync()).NextDue!.Value;
        await desk.RunDueAsync(due,default);
        Assert.Empty(model.Prompts);
        Assert.Equal(due.AddDays(1),(await desk.LayoutAsync()).NextDue);
        Assert.True(await desk.SetControlsAsync(new(Revision:1)));
        await desk.RunDueAsync(due.AddDays(1),default);
        Assert.Contains("Month to date",(await desk.Briefs.SingleAsync()).Body);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    [InlineData(365)]
    public async Task BucketsReconcileAcrossInclusivePeriodBoundaries(int days)
    {
        Add(SalesStage.Won, 1 - days, 200);
        Add(SalesStage.Won, 0, 100);
        Add(SalesStage.Lost, -2, 900);
        Add(SalesStage.Won, -days, 150);
        Add(SalesStage.Won, -2 * days, 5000);
        Add(SalesStage.Negotiation, -1, 1000).FollowUp = today.AddDays(-1);
        Add(SalesStage.Proposal, 0, 200).FollowUp = today;
        Add(SalesStage.Qualified, days - 1, 100);
        Add(SalesStage.Qualified, days, 100);
        await db.SaveChangesAsync();
        var report = await desk.ReportAsync(days);
        Assert.Equal(300, report.Won);
        Assert.Equal(150, report.Prior);
        Assert.Equal(100, report.Delta);
        Assert.Equal(200m / 3, report.WinRate);
        Assert.Equal(300, report.Open);
        Assert.Equal(150, report.Forecast);
        Assert.Equal(1, report.Overdue);
        Assert.Equal(1, report.Stale);
        Assert.Equal(10, report.Buckets.Count);
        Assert.Equal(report.Won, report.Buckets.Where(x => !x.Forecast).Sum(x => x.Amount));
        Assert.Equal(report.Forecast, report.Buckets.Where(x => x.Forecast).Sum(x => x.Amount));
        Assert.Equal(today.AddDays(days - 1), report.Buckets.Last().End);
    }

    [Fact]
    public async Task RoiUsesLifetimeContributionAndNoImplicitReferralCredit()
    {
        var campaign = new Campaign { TenantId = tenant, Name = "Event", Start = today.AddDays(-50), End = today, Spend = 100, Budget = 95 };
        var partner = new PartnerCompany { TenantId = tenant, Name = "External" };
        db.AddRange(campaign, partner, new PartnerCampaign { TenantId = tenant, PartnerId = partner.Id, CampaignId = campaign.Id });
        var old = Add(SalesStage.Won, -45, 100);
        old.CampaignId = campaign.Id;
        old.DirectCost = 20;
        var recent = Add(SalesStage.Won, -1, 250);
        recent.CampaignId = campaign.Id;
        Add(SalesStage.Won, -3, 4000);
        await db.SaveChangesAsync();
        var incomplete = await desk.ReportAsync(30);
        Assert.Null(incomplete.Roi);
        Assert.Equal(0, incomplete.Partners.Single().Revenue);
        recent.DirectCost = 80;
        recent.PartnerId = partner.Id;
        await db.SaveChangesAsync();
        var report = await desk.ReportAsync(30);
        Assert.Equal(4250, report.Won);
        Assert.Equal(350, report.Campaigns.Single().Revenue);
        Assert.Equal(150, report.Roi);
        Assert.Equal(250, report.Partners.Single().Revenue);
        Assert.Equal(1, report.Partners.Single().Shared);
        Assert.Equal(1, report.AtRisk);
        campaign.Spend = 0;
        await db.SaveChangesAsync();
        Assert.Null((await desk.ReportAsync(30)).Roi);
    }

    [Fact]
    public async Task SalesValidatesCampaignPartnerAndCostsWithinTenant()
    {
        var company = new Company { TenantId = tenant, Name = "Team" };
        db.Add(company);
        await db.SaveChangesAsync();
        var other = Guid.NewGuid();
        caller.Resolve(other, owner, TenantRole.Admin);
        var campaign = new Campaign { TenantId = other };
        var partner = new PartnerCompany { TenantId = other };
        db.AddRange(campaign, partner);
        await db.SaveChangesAsync();
        caller.Resolve(tenant, owner, TenantRole.Member);
        var sales = new SalesBook(db, caller);
        var input = new DealInput { Company = company.Id, Value = 123, Name = "Account", Close = today, Campaign = campaign.Id };
        Assert.NotNull(await sales.SaveAsync(input, false));
        input.Campaign = null;
        input.Partner = partner.Id;
        Assert.NotNull(await sales.SaveAsync(input, false));
        input.Partner = null;
        input.DirectCost = -10;
        Assert.NotNull(await sales.SaveAsync(input, false));
        input.DirectCost = 20;
        Assert.Null(await sales.SaveAsync(input, false));
        Assert.Equal(20, (await db.Set<Deal>().SingleAsync()).DirectCost);
    }

    [Fact]
    public async Task LayoutAndBriefingArePrivateAndConcurrentUpdatesAreRejected()
    {
        Assert.False(await desk.SaveAsync(0, ["unknown"], 30, 100, null));
        Assert.False(await desk.SaveAsync(0, ["health", "health"], 30, 100, null));
        Assert.True(await desk.SaveAsync(0, ["health", "forecast"], 90, 350, null));
        Assert.False(await desk.SaveAsync(0, ["health"], 30, 100, null));
        Assert.Equal("health,forecast", (await desk.LayoutAsync()).Widgets);
        Assert.Equal(350, (await desk.ReportAsync(90)).Target);
        Assert.Null((await desk.ReportAsync(30)).Target);
        Assert.True(await desk.GenerateAsync(90, false, default));
        caller.Resolve(tenant, Guid.NewGuid(), TenantRole.Admin);
        Assert.Empty(await desk.Briefs.ToListAsync());
        Assert.Equal(0, (await desk.LayoutAsync()).Revision);
        caller.Resolve(Guid.NewGuid(), owner, TenantRole.Admin);
        Assert.Empty(await desk.Briefs.ToListAsync());
        Assert.Equal(0, (await desk.LayoutAsync()).Revision);
    }

    [Theory]
    [InlineData(TenantRole.Guest)]
    [InlineData(TenantRole.Member)]
    [InlineData(TenantRole.Viewer)]
    public async Task ReducedAccessDisablesSchedulingAndBlocksReports(TenantRole role)
    {
        await desk.SaveAsync(0, ["brief"], 30, null, new(7, 30));
        var layout = await desk.LayoutAsync();
        caller.Resolve(tenant, owner, role);
        await desk.RunDueAsync(layout.NextDue!.Value, default);
        Assert.Null(layout.NextDue);
        Assert.False(await desk.GenerateAsync(30, false, default));
        Assert.False(await desk.SaveAsync(1, ["health"], 30, null, null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desk.ReportAsync(30));
        Assert.Empty(model.Prompts);
    }

    [Fact]
    public async Task ScheduleClaimsOnceAndModelGetsOnlyConditions()
    {
        Add(SalesStage.Won, 0, 67891);
        var creative = new Creative { TenantId = tenant, Title = "Private launch", State = CreativeState.Review };
        db.AddRange(creative,
            new Creative { TenantId = tenant, State = CreativeState.Review, ReviewerId = Guid.NewGuid() },
            new ExpertTurn { TenantId = tenant, OwnerId = Guid.NewGuid(), Expert = "Sales coach", Brief = "Secret", State = DraftState.Review },
            new Delivery { TenantId = tenant, Recipient = "private@example.com", State = DeliveryState.Review },
            Notification.Create(tenant, Guid.NewGuid(), NotificationKind.Automation, "Other admin", "", "/sales"));
        await db.SaveChangesAsync();
        var report = await desk.ReportAsync(30);
        Assert.Equal(2, report.Pending);
        Assert.Empty(report.Alerts);
        await desk.SaveAsync(0, ["brief"], 30, 71234, new(0, 30));
        var due = (await desk.LayoutAsync()).NextDue!.Value;
        Assert.Equal(new TimeSpan(22, 30, 0), due.TimeOfDay);
        await using var other = new TuesdayDbContext(options, caller);
        var concurrent = new ExecutiveDesk(other, caller, hermes);
        await concurrent.LayoutAsync();
        await desk.RunDueAsync(due, default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => concurrent.RunDueAsync(due, default));
        await desk.RunDueAsync(due, default);
        var prompt = Assert.Single(model.Prompts);
        Assert.Contains("below target", prompt);
        Assert.DoesNotContain("Private", prompt);
        Assert.DoesNotContain("example.com", prompt);
        Assert.DoesNotContain("67891", prompt);
        Assert.DoesNotContain("71234", prompt);
        var brief = await desk.Briefs.SingleAsync();
        Assert.Contains("R67,891", brief.Body);
        Assert.Contains("R71,234", brief.Body);
        Assert.Equal(1, (await desk.ReportAsync(30)).Unread);
        Assert.Equal(due.AddDays(1), (await desk.LayoutAsync()).NextDue);
    }

    [Fact]
    public async Task ApprovalPagesKeepInternalDecisionsSeparateFromPartnerReviews()
    {
        for (var i = 0; i < 24; i++)
            db.Add(new Creative { TenantId = tenant, State = CreativeState.Review, Title = $"Draft {i}", Day = today.AddDays(i) });
        db.Add(new Creative { TenantId = tenant, State = CreativeState.Review, ReviewerId = Guid.NewGuid(), Title = "External" });
        await db.SaveChangesAsync();
        var first = await desk.ReportAsync(30, 1);
        var second = await desk.ReportAsync(30, 2);
        Assert.Equal(24, first.Pending);
        Assert.Equal(20, first.Decisions.Count);
        Assert.Equal(4, second.Decisions.Count);
        Assert.Equal("Draft 20", second.Decisions.First().Label);
        Assert.DoesNotContain(first.Decisions.Concat(second.Decisions), x => x.Label == "External");
    }

    [Fact]
    public async Task GeneratedAmountsAndDeadlinesDoNotEnterHistory()
    {
        model.Response = "You have 2 days to close $600.";
        Assert.False(await desk.GenerateAsync(30, false, default));
        Assert.Empty(await desk.Briefs.ToListAsync());
    }

    private sealed class FakeModel : HttpMessageHandler
    {
        public string Response = "Review follow-ups. Confirm campaign spend.";
        public readonly List<string> Prompts = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage { Content = new StringContent("""{"data":[]}""") };
            Prompts.Add(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage { Content = System.Net.Http.Json.JsonContent.Create(
                new { choices = new[] { new { message = new { content = Response } } } }) };
        }
    }

    public void Dispose()
    {
        db.Dispose();
        client.Dispose();
    }
}
