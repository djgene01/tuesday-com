using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Tests.Integration;

public sealed class PartnerSpaceTests
{
    [Fact]
    public async Task AccessBoundariesApplyToLogoDiscussionAndResharing()
    {
        var tenant = new TenantContext();
        var admin = Guid.NewGuid();
        var guest = Guid.NewGuid();
        var id = Guid.NewGuid();
        tenant.Resolve(id, admin, TenantRole.Admin);
        await using var db = new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        var access = new PartnerAccess(db, tenant);
        var space = new PartnerSpace(db, tenant, access);
        var campaign = new Campaign { TenantId = id, Name = "Winter" };
        db.AddRange(campaign, Membership.Create(id, guest, TenantRole.Guest));
        await db.SaveChangesAsync();
        var a = (await access.CreateAsync("Atlas"))!.Value;
        var b = (await access.CreateAsync("Horizon"))!.Value;
        Assert.True(await access.SetGuestAsync(a, guest, true));
        Assert.True(await access.SetCampaignAsync(a, campaign.Id, true));
        Assert.True(await access.SetCampaignAsync(b, campaign.Id, true));
        Assert.False(await space.BrandAsync(a, "#abc;display:none", null, false));
        Assert.True(await space.BrandAsync(a, "#155735", [255,216,255,217], false));
        var first = Assert.Single(await space.PlansAsync(a));
        var second = Assert.Single(await space.PlansAsync(b));
        tenant.Resolve(id, guest, TenantRole.Guest);
        Assert.NotNull(await space.LogoAsync(a));
        Assert.False(await space.BrandAsync(a, "#121212", null, true));
        Assert.Empty(await space.PlansAsync(b));
        Assert.False(await space.PostAsync(a, second.ShareId, "Wrong campaign"));
        Assert.True(await space.PostAsync(a, first.ShareId, "Hello"));
        tenant.Resolve(id, admin, TenantRole.Admin);
        Assert.True(await access.SetCampaignAsync(a, campaign.Id, false));
        Assert.True(await access.SetCampaignAsync(a, campaign.Id, true));
        Assert.Equal(0, Assert.Single(await space.PlansAsync(a)).Notes);
        Assert.False(await space.PostAsync(a, first.ShareId, "Old link"));
        Assert.True(await access.SetGuestAsync(a, guest, false));
        tenant.Resolve(id, guest, TenantRole.Guest);
        Assert.Null(await space.LogoAsync(a));
        Assert.Empty(await space.PlansAsync(a));
    }
}
