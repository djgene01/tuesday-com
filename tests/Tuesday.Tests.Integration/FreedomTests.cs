using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class FreedomTests
{
    private readonly Guid tenant = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext context = new();
    private readonly TuesdayDbContext db;
    private readonly CustomerDesk desk;
    private readonly Company company;
    private readonly Campaign campaign;

    public FreedomTests()
    {
        context.Resolve(tenant,owner,TenantRole.Admin);
        db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,context);
        desk = new CustomerDesk(db,context);
        company = new Company { TenantId = tenant, Name = "Example" };
        campaign = new Campaign { TenantId = tenant, Name = "Demo campaign" };
        db.AddRange(company,campaign);
    }

    private CustomerPlan Plan => new(Guid.Empty,company.Id,"Payroll",1000m,"Annual",
        SalesBook.Today.AddYears(-1),SalesBook.Today.AddDays(10),"Active",campaign.Id,0);


    private FreedomDesk Dashboard => new(db,context,desk);
    private readonly FreedomPlan target = new(10000,3000,500,1000,500,2000,1000,0);

    [Fact]
    public async Task MonthlyTargetsAccountForLossAndRejectInvalidConversions()
    {
        await db.SaveChangesAsync();
        Assert.Null(await Dashboard.Save(target,default));
        var data = await Dashboard.Read(default);
        var start = new DateOnly(data.Today.Year,data.Today.Month,1);
        var funnel = new SalesAssumptions(start.AddMonths(6),800,300,100,33,30,false,0);
        var result = SalesPath.Calculate(data,funnel)!;
        Assert.Equal(new MonthlyObjectives(6,34,6,20,61),result.Targets);
        Assert.Null(SalesPath.Calculate(data,funnel with { Deadline = start }));
        Assert.Null(SalesPath.Calculate(data,funnel with { Close = 0 }));
        Assert.Null(SalesPath.Calculate(data,funnel with { Qualification = 101 }));
        Assert.Null(SalesPath.Calculate(data,funnel with { Cost = 800 }));
        var covered = data with { Revenue = data.Revenue with { Mrr = 20000 } };
        Assert.Equal(0,SalesPath.Calculate(covered,funnel)!.Targets.Leads);
    }

    [Fact]
    public void TargetUsesNetIncomeAndRoundsTimeUp()
    {
        var result = new FreedomForecast(7100,target);
        Assert.Equal(16000,target.Required);
        Assert.Equal(1100,result.Available);
        Assert.Equal(8900,result.Gap);
        Assert.Equal(11,result.Progress);
        Assert.Equal(5,result.Months);
        Assert.Equal(11100,result.At(5));
    }

    [Fact]
    public void NoGrowthDoesNotPromiseAnUnreachableDate()
    {
        var flat = target with { Growth = 0 };
        Assert.Null(new FreedomForecast(0,flat).Months);
        Assert.Equal(0,new FreedomForecast(0,flat).Progress);
        Assert.Equal(0,new FreedomForecast(18000,flat).Months);
        Assert.Equal(100,new FreedomForecast(18000,flat).Progress);
    }

    [Fact]
    public async Task PrivatePlansRejectStaleAndInvalidWrites()
    {
        await db.SaveChangesAsync();
        Assert.Null((await Dashboard.Read(default)).Plan);
        Assert.NotNull(await Dashboard.Save(target with { Income = 0 },default));
        Assert.NotNull(await Dashboard.Save(target with { Payroll = -1 },default));
        Assert.Null(await Dashboard.Save(target,default));
        Assert.NotNull(await Dashboard.Save(target,default));
        Assert.Equal(1,(await Dashboard.Read(default)).Plan!.Revision);
        context.Clear();
        context.Resolve(tenant,Guid.NewGuid(),TenantRole.Admin);
        Assert.Null((await Dashboard.Read(default)).Plan);
        context.Clear();
        context.Resolve(tenant,owner,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Dashboard.Read(default));
    }

    [Fact]
    public async Task AcquisitionCountsDistinctCompaniesAndAllSpend()
    {
        campaign.Spend = 1500;
        db.Add(new Campaign { TenantId = tenant, Name = "No conversions", Spend = 500 });
        await db.SaveChangesAsync();
        Assert.Null((await Dashboard.Read(default)).Cost);
        Assert.Null(await desk.Save(Plan,default));
        Assert.Null(await desk.Save(Plan with { Product = "Additional",Cycle = "Monthly",Amount = 120 },default));
        var report = await Dashboard.Read(default);
        Assert.Equal(1,report.Revenue.Paying);
        Assert.Equal(2000,report.Cost);
        Assert.Equal(1500,report.Acquisition.First().Cost);
        Assert.Equal(203.33m,report.Revenue.Mrr);
    }
}
