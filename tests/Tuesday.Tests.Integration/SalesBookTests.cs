using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Tests.Integration;

public sealed class SalesBookTests
{
    [Fact]
    public void ForecastExcludesClosedDealsAndSupportsReopening()
    {
        var d = new Deal { Value = 185000 };
        var day = SalesBook.Today;
        Assert.Equal(18500m, d.Forecast);
        d.SaveStage(SalesStage.Qualified, day);
        Assert.Equal(55500m, d.Forecast);
        d.SaveStage(SalesStage.Won, day);
        d.SaveStage(SalesStage.Won, day.AddDays(2));
        Assert.Equal(day, d.Closed);
        Assert.Equal(0m, d.Forecast);
        d.SaveStage(SalesStage.Lost, day);
        Assert.Equal(0m, d.Forecast);
        d.SaveStage(SalesStage.Negotiation, day);
        Assert.Null(d.Closed);
        Assert.Equal(148000m, d.Forecast);
    }

    [Fact]
    public async Task SalesWritesRequireMembershipMatchingContactsAndCurrentRevision()
    {
        var tenant = new TenantContext();
        var id = Guid.NewGuid();
        var actor = Guid.NewGuid();
        tenant.Resolve(id, actor, TenantRole.Member);
        var options = new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new TuesdayDbContext(options, tenant);
        var book = new SalesBook(db, tenant);
        var org = new Company { Name = "Demo", TenantId = id };
        var person = new Contact { CompanyId = org.Id, TenantId = id, Name = "Person", Email = "person@example.org" };
        db.AddRange(org, person);
        await db.SaveChangesAsync();
        var input = new DealInput { Name = "Trial", Company = org.Id, Close = SalesBook.Today, Contact = Guid.NewGuid(), Value = 550 };
        Assert.NotNull(await book.SaveAsync(input, false));
        input.Contact = person.Id;
        Assert.Null(await book.SaveAsync(input, false));
        var deal = await db.Set<Deal>().SingleAsync();
        input.Id = deal.Id;
        input.Stage = SalesStage.Proposal;
        Assert.NotNull(await book.SaveAsync(input, true));
        input.Revision = deal.Revision;
        tenant.Resolve(id, actor, TenantRole.Guest);
        Assert.NotNull(await book.SaveAsync(input, true));
        tenant.Resolve(Guid.NewGuid(), actor, TenantRole.Member);
        Assert.NotNull(await book.SaveAsync(input, true));
        tenant.Resolve(id, actor, TenantRole.Member);
        Assert.Null(await book.SaveAsync(input, true));
        Assert.Equal(330m, deal.Forecast);
        Assert.Equal(2, await db.Set<DealEvent>().CountAsync());
    }
}
