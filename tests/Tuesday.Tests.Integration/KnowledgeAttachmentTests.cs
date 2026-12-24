using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Web;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Identity;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;

namespace Tuesday.Tests.Integration;

public sealed class KnowledgeAttachmentTests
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

    private static KnowledgeEntry Entry() => new() { Kind = "Product", Title = "Demo", Body = "Customer guide" };
    private static KnowledgeFileChanges Upload(string name = "Guide.txt") =>
        new([new(name,"Product details"u8.ToArray())],[]);

    [Fact]
    public async Task ApprovalSharesFilesOnlyWithSelectedPartnerAndDraftRevokesSharing()
    {
        await using var db = Create();
        var desk = new KnowledgeDesk(db,context);
        var partner = new PartnerCompany { TenantId = tenantId, Name = "Demo" };
        var member = new PartnerMember { TenantId = tenantId, PartnerId = partner.Id, UserId = Guid.NewGuid() };
        db.AddRange(partner,member);
        await db.SaveChangesAsync();
        var input = Entry();
        input.PartnerId = partner.Id;
        var id = (await desk.SaveAsync(null,input,"approve",files:Upload())).Id!.Value;
        var file = Assert.Single(await desk.FilesAsync(id));
        context.Resolve(tenantId,Guid.NewGuid(),TenantRole.Guest);
        Assert.Null(await desk.DownloadAsync(id,file.Id));
        context.Resolve(tenantId,member.UserId,TenantRole.Guest);
        Assert.Equal("Guide.txt",(await desk.DownloadAsync(id,file.Id))!.Name);
        context.Resolve(Guid.NewGuid(),admin,TenantRole.Admin);
        Assert.Null(await desk.DownloadAsync(id,file.Id));
        context.Resolve(tenantId,admin,TenantRole.Admin);
        input.Revision = 1;
        Assert.Null((await desk.SaveAsync(id,input,"draft")).Error);
        context.Resolve(tenantId,member.UserId,TenantRole.Guest);
        Assert.Null(await desk.DownloadAsync(id,file.Id));
    }

    [Fact]
    public async Task FilesCannotBeSwappedAcrossEntriesOrDeletedWithStaleRevision()
    {
        await using var db = Create();
        var desk = new KnowledgeDesk(db,context);
        var entry = Entry();
        var id = (await desk.SaveAsync(null,entry,"draft",files:Upload())).Id!.Value;
        var second = (await desk.SaveAsync(null,entry,"draft",files:Upload())).Id!.Value;
        var file = Assert.Single(await desk.FilesAsync(id));
        Assert.Null(await desk.DownloadAsync(second,file.Id));
        var deletion = new KnowledgeFileChanges([],[file.Id]);
        Assert.NotNull((await desk.SaveAsync(id,entry,"draft",files:deletion)).Error);
        entry.Revision = 1;
        Assert.NotNull((await desk.SaveAsync(second,entry,"draft",files:deletion)).Error);
        Assert.NotNull(await desk.DownloadAsync(id,file.Id));
        Assert.Null((await desk.SaveAsync(id,entry,"draft",files:deletion)).Error);
        Assert.Null(await desk.DownloadAsync(id,file.Id));
        Assert.Equal(2,await db.IntegrationSettings.CountAsync());
    }

    [Fact]
    public async Task RejectUnsupportedDocumentsAndUnsafeNamesBeforePersistence()
    {
        await using var db = Create();
        var desk = new KnowledgeDesk(db,context);
        foreach (var name in new[] { "../bad.txt","fake.pdf","fake.docx","program.exe","page.html" })
            Assert.NotNull((await desk.SaveAsync(null,Entry(),"draft",files:Upload(name))).Error);
        var huge = new KnowledgeFileChanges([new("large.txt",new byte[KnowledgeDesk.MaxFileSize+1])],[]);
        Assert.NotNull((await desk.SaveAsync(null,Entry(),"draft",files:huge)).Error);
        Assert.Empty(db.IntegrationSettings);
        Assert.Empty(desk.Visible);
    }

    [Fact]
    public async Task OnlyAdminCanAttachAndReplaceFiles()
    {
        await using var db = Create();
        var desk = new KnowledgeDesk(db,context);
        context.Resolve(tenantId,Guid.NewGuid(),TenantRole.Member);
        Assert.NotNull((await desk.SaveAsync(null,Entry(),"draft",files:Upload())).Error);
        context.Resolve(tenantId,admin,TenantRole.Admin);
        Assert.NotNull((await desk.SaveAsync(null,Entry(),"draft",proposal:true,files:Upload())).Error);
        var changes = new KnowledgeFileChanges([new("Manual.pdf","%PDF-1.7"u8.ToArray()),new("Readme.md","Guide"u8.ToArray())],[]);
        var id = (await desk.SaveAsync(null,Entry(),"draft",files:changes)).Id!.Value;
        Assert.Equal(2,(await desk.FilesAsync(id)).Length);
    }
}
