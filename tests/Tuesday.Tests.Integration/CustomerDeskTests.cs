using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class CustomerDeskTests
{
    private readonly Guid tenant = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext context = new();
    private readonly TuesdayDbContext db;
    private readonly CustomerDesk desk;
    private readonly Company company;
    private readonly Campaign campaign;

    public CustomerDeskTests()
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

    [Fact]
    public async Task AnnualNormalizationDistinctCustomersAndRevisionChecks()
    {
        await db.SaveChangesAsync();
        Assert.Null(await desk.Save(Plan,default));
        var original = Assert.Single((await desk.Report(default)).Plans).Plan;
        Assert.Equal(original.Id,desk.SavedId);
        Assert.Null(await desk.Save(Plan with { Product = "Extras",Cycle = "Monthly",Amount = 20 },default));
        var report = await desk.Report(default);
        Assert.Equal(103.33m,report.Mrr);
        Assert.Equal(1240m,report.Arr);
        Assert.Equal(1,report.Paying);
        Assert.Equal(1,Assert.Single(report.Sources).Customers);
        Assert.Equal(2,report.Renewing);
        Assert.Null(await desk.Save(original with { Status = "Cancelled" },default));
        Assert.NotNull(await desk.Save(original,default));
        Assert.Null(desk.SavedId);
        Assert.Equal(20m,(await desk.Report(default)).Mrr);
    }

    [Fact]
    public async Task ExpiredUnpaidAndFuturePlansDoNotCount()
    {
        await db.SaveChangesAsync();
        Assert.Null(await desk.Save(Plan with { Renewal = SalesBook.Today.AddDays(-2) },default));
        Assert.Null(await desk.Save(Plan with { Status = "PastDue" },default));
        Assert.Null(await desk.Save(Plan with { Start = SalesBook.Today.AddDays(1) },default));
        var report = await desk.Report(default);
        Assert.Equal(0m,report.Mrr);
        Assert.Equal(0,report.Paying);
        Assert.Equal(2,report.AtRisk);
        Assert.Equal(2,(await CustomerDesk.Risks(db,default)).Length);
    }

    [Fact]
    public async Task ContactHistoryChangesHealthAndTenantBoundariesApply()
    {
        await db.SaveChangesAsync();
        Assert.NotNull(await desk.Save(Plan with { CampaignId = Guid.NewGuid() },default));
        Assert.Null(await desk.Save(Plan with { Renewal = SalesBook.Today.AddMonths(2) },default));
        Assert.Equal(1,(await desk.Report(default)).AtRisk);
        var contact = new Contact { TenantId = tenant, CompanyId = company.Id, Name = "Sam", Email = "sam@example.org" };
        db.Add(contact);
        db.Add(new Interaction { TenantId = tenant, ContactId = contact.Id, AuthorId = owner, Channel = "Meeting", Note = "Reviewed usage" });
        await db.SaveChangesAsync();
        Assert.Equal(0,(await desk.Report(default)).AtRisk);
        Assert.Equal(2,(await desk.History(company.Id,default)).Length);
        context.Clear();
        context.Resolve(Guid.NewGuid(),owner,TenantRole.Admin);
        Assert.Empty(await desk.History(company.Id,default));
        Assert.Empty((await desk.Report(default)).Plans);
        Assert.NotNull(await desk.Save(Plan,default));
        context.Clear();
        context.Resolve(tenant,owner,TenantRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desk.Report(default));
    }
}
