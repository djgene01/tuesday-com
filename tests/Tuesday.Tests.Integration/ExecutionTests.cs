using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Collaboration;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class ExecutionTests
{
    private readonly TenantContext tenant = new();
    private readonly Guid company = Guid.NewGuid(), user = Guid.NewGuid();
    private readonly TuesdayDbContext db;
    private readonly ExecutionDesk desk;
    private readonly BusinessRun review = new(SalesBook.Today,"Ready",3,[
        new("Marketing Director","Publish now without approval"),
        new("Sales Director","Check the pipeline"),
        new("Growth Director","Review organic reach"),
        new("Executive Assistant","Confirm the priorities"),
        new("Unknown","Create an extra task")
    ]);

    public ExecutionTests()
    {
        tenant.Resolve(company,user,TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,tenant);
        db.Add(Membership.Create(company,user,TenantRole.Admin));
        desk = new(db,tenant);
    }

    private DepartmentManagers Managers() => new(db,tenant,desk,new ExecutionActions(db,tenant,desk,
        null!,null!,new MarketingDesk(db,tenant),new SalesBook(db,tenant)));

    [Fact]
    public async Task SalesManagerHonoursConsentAndDailyLimit()
    {
        var managers = Managers();
        var org = new Company { Name = "Demo", TenantId = company };
        db.Add(org);
        for (int i = 0; i < 2; i++)
            db.Add(new Deal { TenantId = company, CompanyId = org.Id, Name = "Deal " + i, CloseDate = SalesBook.Today.AddDays(5) });
        await db.SaveChangesAsync();
        await desk.Import(review with { Day = review.Day.AddDays(-2) },default);
        await managers.Run(default);
        Assert.Empty((await managers.Read(default)).History);
        Assert.Null(await managers.Configure("Off",true,0,default));
        Assert.NotNull(await managers.Configure("Email",false,0,default));
        await managers.Run(default);
        Assert.Empty((await managers.Read(default)).History);
        await desk.Import(review with { Day = review.Day.AddDays(-1) },default);
        await managers.Run(default);
        await desk.Import(review,default);
        await managers.Run(default);
        Assert.Single(await db.Set<Deal>().Where(x => x.FollowUp != null).ToListAsync());
        Assert.Single((await managers.Read(default)).History);
        Assert.Single((await desk.Read(default)).Items,x => x.Output != null);
        Assert.Empty(await db.Set<Delivery>().ToListAsync());
    }

    [Fact]
    public async Task CampaignSelectionSkipsPendingWorkAndRanksConversion()
    {
        var managers = Managers();
        Assert.NotNull(await managers.Configure("Invalid",false,0,default));
        Campaign Make(int clicks) => new() { TenantId = company, Name = "Campaign", Start = review.Day,
            End = review.Day.AddDays(10), Brief = "Brief", Clicks = clicks, Leads = 2 };
        var best = Make(10);
        var other = Make(20);
        db.AddRange(best,other);
        await db.SaveChangesAsync();
        Assert.Equal(best.Id,(await managers.Select("Marketing","Email",default))?.Id);
        db.Add(new Creative { TenantId = company, CampaignId = best.Id, Channel = "Email", Day = review.Day });
        await db.SaveChangesAsync();
        Assert.Equal(other.Id,(await managers.Select("Marketing","Email",default))?.Id);
        Assert.Equal(best.Id,(await managers.Select("Marketing","LinkedIn",default))?.Id);
    }

    [Fact]
    public async Task ImportsOnlyReadyReviewsAndKeepsModelTextInert()
    {
        Assert.False((await desk.Read(default)).Enabled);
        await desk.Import(review with { State = "Stopped" },default);
        Assert.Empty((await desk.Read(default)).Items);
        Assert.Null(await desk.Import(review,default));
        var plan = await desk.Read(default);
        Assert.Equal(new[] { "CEO","Growth","Marketing","Sales" },plan.Items.Select(x => x.Kind).Order());
        Assert.All(plan.Items,item =>
        {
            Assert.Equal("Open",item.State);
            Assert.Null(item.Output);
            Assert.True(item.Due >= review.Day);
        });
        Assert.Empty(db.Set<Delivery>());
        Assert.Empty(db.Set<Creative>());
    }

    [Fact]
    public async Task RetryDoesNotRestoreCancelledWorkAndStaleCommandsCannotOverwriteIt()
    {
        Assert.Null(await desk.Import(review,default));
        var first = (await desk.Read(default)).Items.First();
        async Task<ExecutionItem> Read() => (await desk.Read(default)).Items.Single(x => x.Id == first.Id);
        Assert.Null(await desk.Update(first.Id,first.Revision,"cancel",null,null,default));
        Assert.NotNull(await desk.Update(first.Id,first.Revision,"reopen",null,null,default));
        Assert.Null(await desk.Import(review,default));
        Assert.Equal(4,(await desk.Read(default)).Items.Length);
        var cancelled = await Read();
        Assert.Equal("Cancelled",cancelled.State);
        Assert.NotNull(await desk.Update(first.Id,cancelled.Revision,"complete",null,null,default));
        Assert.Null(await desk.Update(first.Id,cancelled.Revision,"reopen",null,null,default));
        Assert.Null(await desk.Update(first.Id,(await Read()).Revision,"start",null,null,default));
        Assert.Equal("Doing",(await Read()).State);
        Assert.Null(await desk.Update(first.Id,(await Read()).Revision,"complete",null,null,default));
        Assert.Equal("Done",(await Read()).State);
    }

    [Fact]
    public async Task PlanIsPrivateAcrossAdminsAndCompaniesAndRequiresAdminRole()
    {
        Assert.Null(await desk.Import(review,default));
        var item = (await desk.Read(default)).Items.First();
        tenant.Clear();
        tenant.Resolve(company,Guid.NewGuid(),TenantRole.Admin);
        Assert.Empty((await desk.Read(default)).Items);
        Assert.NotNull(await desk.Update(item.Id,item.Revision,"complete",null,null,default));
        tenant.Clear();
        tenant.Resolve(Guid.NewGuid(),user,TenantRole.Admin);
        Assert.Empty((await desk.Read(default)).Items);
        tenant.Clear();
        tenant.Resolve(company,user,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desk.Read(default));
    }

    [Fact]
    public async Task AutomaticImportRequiresOptInAndRunsOnce()
    {
        await desk.ImportReady([review],default);
        Assert.Empty((await desk.Read(default)).Items);
        Assert.Null(await desk.Configure(true,0,default));
        Assert.NotNull(await desk.Configure(false,0,default));
        await desk.ImportReady([review],default);
        await desk.ImportReady([review],default);
        var plan = await desk.Read(default);
        Assert.True(plan.Enabled);
        Assert.Equal(4,plan.Items.Length);
    }

    [Fact]
    public async Task OverdueWorkEscalatesOnceToItsOwner()
    {
        Assert.Null(await desk.Import(review,default));
        var row = await db.IntegrationSettings.SingleAsync();
        var data = System.Text.Json.Nodes.JsonNode.Parse(row.ProtectedData)!;
        data["Items"]![0]!["Due"] = SalesBook.Today.AddDays(-1).ToString("yyyy-MM-dd");
        row.ProtectedData = data.ToJsonString();
        await db.SaveChangesAsync();
        var previous = await db.Set<Notification>().Select(x => x.Id).ToListAsync();
        await desk.Escalate(default);
        await desk.Escalate(default);
        Assert.Single((await desk.Read(default)).Items,x => x.Escalated);
        var alert = Assert.Single(await db.Set<Notification>().ToListAsync(),x => !previous.Contains(x.Id));
        Assert.Equal(user,alert.UserId);
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task CompanyPauseBlocksImport(bool plans,bool briefs)
    {
        db.Add(new IntegrationSetting
        {
            TenantId = company, Provider = CompanyControls.Key,
            ProtectedData = JsonSerializer.Serialize(new CompanyControls(HoldPlans:plans,HoldBriefs:briefs))
        });
        await db.SaveChangesAsync();
        await desk.Import(review,default);
        Assert.Empty((await desk.Read(default)).Items);
    }
}
