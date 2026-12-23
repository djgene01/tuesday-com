using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Identity;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Tests.Integration;

public sealed class PartnerAccessTests
{
    private readonly Guid tenantId = Guid.NewGuid(), admin = Guid.NewGuid();
    private readonly TenantContext context = new();

    private TuesdayDbContext Create()
    {
        context.Resolve(tenantId, admin, TenantRole.Admin);
        var options = new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new TuesdayDbContext(options, context);
    }

    [Fact]
    public async Task GuestAccessIsExplicitRevocableAndIndependentOfOtherCompanies()
    {
        await using var db = Create();
        var access = new PartnerAccess(db, context);
        var guest = new ApplicationUser { Email = "partner@example.org" };
        db.AddRange(guest, Membership.Create(tenantId, guest.Id, TenantRole.Guest),
            Membership.Create(tenantId, admin, TenantRole.Admin));
        await db.SaveChangesAsync();
        var first = (await access.CreateAsync("First"))!.Value;
        var second = (await access.CreateAsync("Second"))!.Value;
        Assert.Null(await access.CreateAsync(" FIRST "));
        Assert.False(await access.RenameAsync(second, "first"));
        Assert.True(await access.RenameAsync(second, "Updated"));
        Assert.False(await access.SetGuestAsync(first, admin, true));
        Assert.True(await access.SetGuestAsync(first, guest.Id, true));
        Assert.False(await access.SetGuestAsync(first, guest.Id, true));
        Assert.True(Assert.Single(await access.GuestsAsync(first)).Shared);

        context.Resolve(tenantId, guest.Id, TenantRole.Guest);
        Assert.Equal(first, Assert.Single(await access.CompaniesAsync()).Id);
        Assert.True(await access.CanAccessAsync(first));
        Assert.False(await access.CanAccessAsync(second));
        Assert.False(await access.CanEditAsync(first));
        Assert.Empty(await access.GuestsAsync(first));
        Assert.False(await access.SetGuestAsync(second, guest.Id, true));
        context.Resolve(tenantId, admin, TenantRole.Admin);
        Assert.True(await access.SetGuestAsync(first, guest.Id, false));
        context.Resolve(tenantId, guest.Id, TenantRole.Guest);
        Assert.False(await access.CanAccessAsync(first));
        Assert.Equal(5, await db.AuditEntries.CountAsync());
    }

    [Fact]
    public async Task OnlyAdminsCanManageAndCrossTenantSharingIsRefused()
    {
        await using var db = Create();
        var access = new PartnerAccess(db, context);
        var id = (await access.CreateAsync("Company"))!.Value;
        var campaign = new Campaign { TenantId = tenantId, Name = "Spring" };
        db.Add(campaign);
        await db.SaveChangesAsync();
        Assert.True(await access.SetCampaignAsync(id, campaign.Id, true));
        Assert.False(await access.SetCampaignAsync(id, campaign.Id, true));
        Assert.True(Assert.Single(await access.CampaignsAsync(id)).Shared);
        context.Resolve(tenantId, Guid.NewGuid(), TenantRole.Member);
        Assert.True(await access.CanEditAsync(id));
        Assert.False(await access.SetCampaignAsync(id, campaign.Id, false));
        Assert.False(await access.RenameAsync(id, "Other"));
        Assert.Null(await access.CreateAsync("No"));
        context.Resolve(tenantId, Guid.NewGuid(), TenantRole.Viewer);
        Assert.Empty(await access.CompaniesAsync());
        context.Resolve(Guid.NewGuid(), Guid.NewGuid(), TenantRole.Admin);
        Assert.False(await access.CanAccessAsync(id));
        Assert.False(await access.SetCampaignAsync(id, campaign.Id, false));
        var other = (await access.CreateAsync("Company"))!.Value;
        Assert.False(await access.SetCampaignAsync(other, campaign.Id, true));
        context.Resolve(tenantId, admin, TenantRole.Admin);
        Assert.True(await access.SetCampaignAsync(id, campaign.Id, false));
        Assert.False(Assert.Single(await access.CampaignsAsync(id)).Shared);
        context.Clear();
        Assert.Empty(await access.CompaniesAsync());
    }
}
