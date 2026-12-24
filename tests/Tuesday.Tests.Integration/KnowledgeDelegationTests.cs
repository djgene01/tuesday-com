using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Automations;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class KnowledgeDelegationTests : IDbContextFactory<TuesdayDbContext>
{
    private readonly Guid company = Guid.NewGuid(), owner = Guid.NewGuid();
    private readonly TenantContext tenant = new();
    private readonly DbContextOptions<TuesdayDbContext> options = new DbContextOptionsBuilder<TuesdayDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    public TuesdayDbContext CreateDbContext() => new(options,tenant);

    private async Task<(Guid Token,Guid Entry)> Setup(bool manage = true)
    {
        tenant.Resolve(company,owner,TenantRole.Admin);
        await using var db = CreateDbContext();
        db.Add(Membership.Create(company,owner,TenantRole.Admin));
        var entry = new KnowledgeEntry { TenantId = company,AuthorId = owner,Kind = "Feature",
            Title = "Payroll",Body = "Track hours",Revision = 1 };
        db.Add(entry);
        await db.SaveChangesAsync();
        var service = new ApiTokenService(this);
        await service.IssueMcpAsync(company,owner,"Agent",manage);
        return ((await service.ListAsync(owner)).Single().Id,entry.Id);
    }

    [Fact]
    public async Task ApprovalRequiresExactDelegationAndReviewedDraft()
    {
        var (token,id) = await Setup();
        await using var db = CreateDbContext();
        var grants = new KnowledgeDelegation(db,tenant);
        Assert.NotNull(await grants.Approve(token,id,1,false,default));
        Assert.True(await grants.Save(token,0,KnowledgeGrant.Internal));
        Assert.False(await grants.Save(token,0,KnowledgeGrant.References));
        Assert.NotNull(await grants.Approve(token,id,1,true,default));
        Assert.NotNull(await grants.Approve(token,id,2,false,default));
        Assert.Null(await grants.Approve(token,id,1,false,default));
        Assert.NotNull(await grants.Approve(token,id,2,false,default));
        var entry = await db.Set<KnowledgeEntry>().SingleAsync();
        Assert.Equal(KnowledgeState.Approved,entry.State);
        Assert.False(entry.AgentUse);
        Assert.Null(entry.PartnerId);
        Assert.Equal(2,entry.Revision);
        Assert.Single(db.AuditEntries.Where(x => x.Action == "mcp.knowledge_approval"));
    }

    [Fact]
    public async Task ReferencesRequireExplicitPermissionAndRevocationAppliesImmediately()
    {
        var (token,id) = await Setup();
        await using var db = CreateDbContext();
        var grants = new KnowledgeDelegation(db,tenant);
        Assert.True(await grants.Save(token,0,KnowledgeGrant.References));
        Assert.True(await grants.Save(token,1,KnowledgeGrant.Off));
        Assert.NotNull(await grants.Approve(token,id,1,true,default));
        Assert.True(await grants.Save(token,2,KnowledgeGrant.References));
        Assert.Null(await grants.Approve(token,id,1,true,default));
        Assert.True((await db.Set<KnowledgeEntry>().SingleAsync()).AgentUse);
        Assert.True(await new ApiTokenService(this).RevokeAsync(owner,token));
        Assert.Equal(KnowledgeGrant.Off,(await grants.Read(token)).Level);
    }

    [Fact]
    public async Task ReadOnlyTokensCannotReceiveGrants()
    {
        var (token,id) = await Setup(false);
        await using var db = CreateDbContext();
        var grants = new KnowledgeDelegation(db,tenant);
        Assert.False(await grants.Save(token,0,KnowledgeGrant.References));
        Assert.NotNull(await grants.Approve(token,id,1,false,default));
    }
}
