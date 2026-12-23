using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Tests.Integration;

public sealed class MarketingDeskTests
{
    private readonly TenantContext tenant = new();
    private readonly Guid id = Guid.NewGuid(), owner = Guid.NewGuid(), guest = Guid.NewGuid();
    private readonly DateOnly today = SalesBook.Today;

    private TuesdayDbContext Create()
    {
        tenant.Resolve(id, owner, TenantRole.Member);
        return new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
    }

    [Fact]
    public async Task PartnerReviewOnlyExposesAssignedVersion()
    {
        await using var db = Create();
        var desk = new MarketingDesk(db, tenant);
        db.Add(Membership.Create(id, guest, TenantRole.Guest));
        Assert.Null(await desk.CampaignAsync(null, new Campaign { Name = "Winter", Start = today, End = today }));
        var plan = await db.Set<Campaign>().SingleAsync();
        var input = new Creative { CampaignId = plan.Id, Day = today, Channel = "Email", Title = "A", Copy = "B" };
        Assert.NotNull(await desk.SaveAsync(null, input, [1, 2], false));
        Assert.Null(await desk.SaveAsync(null, input, [255,216,255,217], false));
        var c = await desk.Visible.SingleAsync();
        var image = c.AssetId!.Value;
        Assert.Null(await desk.ActAsync(c.Id, 1, "submit", guest, null));
        var request = await db.Notifications.SingleAsync();
        Assert.Equal(guest, request.UserId);
        Assert.Equal($"/marketing?view=edit&id={c.Id}", request.LinkUrl);
        Assert.NotNull(await desk.ActAsync(c.Id, 2, "approve", null, null));
        tenant.Resolve(id, Guid.NewGuid(), TenantRole.Guest);
        Assert.Empty(await desk.Visible.ToListAsync());
        Assert.Null(await desk.ImageAsync(image));
        Assert.NotNull(await desk.ActAsync(c.Id, 2, "approve", null, null));
        tenant.Resolve(Guid.NewGuid(), guest, TenantRole.Guest);
        Assert.Null(await desk.ImageAsync(image));
        tenant.Resolve(id, guest, TenantRole.Guest);
        Assert.NotNull(await desk.ImageAsync(image));
        Assert.NotNull(await desk.ActAsync(c.Id, 2, "changes", null, ""));
        Assert.Null(await desk.ActAsync(c.Id, 2, "changes", null, "Change headline"));
        var reply = await db.Notifications.SingleAsync();
        Assert.Equal(owner, reply.UserId);
        Assert.Equal("Changes requested", reply.Title);
        Assert.Null(await desk.ImageAsync(image));
        tenant.Resolve(id, owner, TenantRole.Admin);
        input.Revision = 3;
        input.Title = "Revised";
        input.Copy = "Updated caption";
        Assert.Null(await desk.SaveAsync(c.Id, input, [255,216,255,0,217], false));
        Assert.NotNull(await desk.ImageAsync(image));
        var previous = await db.Set<CreativeReview>().SingleAsync(r => r.Revision == 3);
        Assert.Equal(guest, previous.ActorId);
        Assert.Equal("A", previous.Title);
        Assert.Equal("B", previous.Copy);
        Assert.Equal(image, previous.AssetId);
        Assert.Equal("Change headline", previous.Note);
        Assert.Null(await desk.ActAsync(c.Id, 4, "submit", guest, null));
        tenant.Resolve(id, guest, TenantRole.Guest);
        Assert.Null(await desk.ImageAsync(image));
        Assert.NotNull(await desk.ImageAsync(c.AssetId!.Value));
        Assert.NotNull(await desk.ActAsync(c.Id, 2, "approve", null, null));
        Assert.Null(await desk.ActAsync(c.Id, 5, "approve", null, null));
        Assert.Null(await desk.ImageAsync(image));
        tenant.Resolve(id, owner, TenantRole.Admin);
        Assert.Equal(2, await db.Notifications.CountAsync(n => n.UserId == owner));
        Assert.False(await db.Notifications.AnyAsync(n => n.UserId == guest));
        Assert.Null(await desk.ActAsync(c.Id, 6, "published", null, null));
        Assert.Equal(7, await db.Set<CreativeReview>().CountAsync());
    }

    [Fact]
    public async Task CampaignLimitsAndReviewWithdrawalAreEnforced()
    {
        await using var db = Create();
        var desk = new MarketingDesk(db, tenant);
        var input = new Campaign { Name = "Winter", Start = today, End = today, Spend = -1 };
        Assert.NotNull(await desk.CampaignAsync(null, input));
        input.Spend = 2000;
        Assert.Null(await desk.CampaignAsync(null, input));
        var plan = await db.Set<Campaign>().SingleAsync();
        var post = new Creative { CampaignId = plan.Id, Day = today.AddDays(1), Channel = "Email", Title = "A", Copy = "B" };
        Assert.NotNull(await desk.SaveAsync(null, post, null, false));
        post.Day = today;
        Assert.Null(await desk.SaveAsync(null, post, null, false));
        var c = await desk.Visible.SingleAsync();
        Assert.NotNull(await desk.ActAsync(c.Id, 1, "submit", Guid.NewGuid(), null));
        Assert.Null(await desk.ActAsync(c.Id, 1, "submit", null, null));
        Assert.Null(await desk.ActAsync(c.Id, 2, "withdraw", null, null));
        Assert.NotNull(await desk.ActAsync(c.Id, 2, "approve", null, null));
        Assert.Equal(CreativeState.Draft, c.State);
    }
}
