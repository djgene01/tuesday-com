using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class PartnerLibraryTests
{
    private readonly TenantContext tenant = new();
    private readonly Guid tenantId = Guid.NewGuid();
    private readonly Guid admin = Guid.NewGuid();
    private readonly Guid guest = Guid.NewGuid();

    private TuesdayDbContext Create()
    {
        tenant.Resolve(tenantId, admin, TenantRole.Admin);
        return new TuesdayDbContext(new DbContextOptionsBuilder<TuesdayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
    }

    private static FormFile Upload(string name, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "asset", name);

    [Fact]
    public async Task UploadRequiresMatchingBytesAndExtension()
    {
        await using var db = Create();
        var library = new PartnerLibrary(db, tenant, new PartnerAccess(db, tenant));
        var company = new PartnerCompany { Name = "Test", TenantId = tenantId };
        db.Add(company);
        await db.SaveChangesAsync();
        Assert.NotNull(await library.UploadAsync(company.Id, Upload("file.svg", "<svg/>"u8.ToArray()), default));
        Assert.NotNull(await library.UploadAsync(company.Id, Upload("file.jpg", "%PDF-"u8.ToArray()), default));
        Assert.NotNull(await library.UploadAsync(company.Id, Upload("file.png", []), default));
        Assert.NotNull(await library.UploadAsync(company.Id, Upload("file.pdf", new byte[8388609]), default));
        Assert.Empty(await library.ListAsync(company.Id));
        Assert.Null(await library.UploadAsync(company.Id, Upload("folder/brief.PDF", "%PDF-1.7"u8.ToArray()), default));
        var entry = Assert.Single(await library.ListAsync(company.Id));
        Assert.Equal("brief.PDF", entry.Name);
        Assert.False(entry.Image);
        Assert.True(entry.Own);
        Assert.Equal("application/pdf", entry.Mime);
    }

    [Fact]
    public async Task FileAccessChecksPartnerTenantAndUploadOwnerOnEachAction()
    {
        await using var db = Create();
        var library = new PartnerLibrary(db, tenant, new PartnerAccess(db, tenant));
        var company = new PartnerCompany { Name = "Test", TenantId = tenantId };
        var other = new PartnerCompany { Name = "Other", TenantId = tenantId };
        var share = new PartnerMember { TenantId = tenantId, PartnerId = company.Id, UserId = guest };
        db.AddRange(company, other, share, Membership.Create(tenantId, guest, TenantRole.Guest));
        await db.SaveChangesAsync();
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRikAAAAASUVORK5CYII=");
        Assert.Null(await library.UploadAsync(company.Id, Upload("logo.png", bytes), default));
        var file = Assert.Single(await library.ListAsync(company.Id));
        Assert.True(file.Image);
        Assert.Null(await library.ReadAsync(other.Id, file.Id));

        tenant.Resolve(tenantId, guest, TenantRole.Guest);
        Assert.NotNull(await library.UploadAsync(other.Id, Upload("logo.png", bytes), default));
        Assert.Equal(bytes, (await library.ReadAsync(company.Id, file.Id))!.Bytes);
        Assert.False(await library.RemoveAsync(company.Id, file.Id));
        Assert.Null(await library.UploadAsync(company.Id, Upload("guest.png", bytes), default));
        var own = Assert.Single(await library.ListAsync(company.Id), f => f.Own);
        Assert.True(await library.RemoveAsync(company.Id, own.Id));

        tenant.Resolve(Guid.NewGuid(), admin, TenantRole.Admin);
        Assert.Null(await library.ReadAsync(company.Id, file.Id));
        tenant.Resolve(tenantId, admin, TenantRole.Admin);
        db.Remove(share);
        await db.SaveChangesAsync();
        tenant.Resolve(tenantId, guest, TenantRole.Guest);
        Assert.Empty(await library.ListAsync(company.Id));
        Assert.Null(await library.ReadAsync(company.Id, file.Id));
        tenant.Resolve(tenantId, admin, TenantRole.Admin);
        Assert.True(await library.RemoveAsync(company.Id, file.Id));
    }
}
