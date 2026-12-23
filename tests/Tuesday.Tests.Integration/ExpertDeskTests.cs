using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Boards;
using Tuesday.Domain.Tenancy;
using Tuesday.Domain.Workspaces;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Infrastructure.Queries;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class ExpertDeskTests
{
    [Fact]
    public async Task ReviewIsPrivateAndCanPublishOnlyOnceOnAnInternalBoard()
    {
        var options = new DbContextOptionsBuilder<TuesdayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var tenant = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var caller = new TenantContext();
        caller.Resolve(tenant, owner, TenantRole.Member);
        await using var db = new TuesdayDbContext(options, caller);
        using var http = new HttpClient();
        var desk = new ExpertDesk(db, caller, new HermesExperts(http, new ConfigurationBuilder().Build(), caller), new WorkspaceQueries(db));
        var workspace = Workspace.Create(tenant, "Team", WorkspaceVisibility.Open, owner);
        var board = Board.Create(tenant, workspace.Id, "Plan", BoardType.Main, owner);
        var turn = new ExpertTurn { TenantId = tenant, OwnerId = owner, Expert = "Sales coach",
            Brief = "Write", Answer = "Original", State = DraftState.Review };
        var grant = BoardGrant.Create(tenant, board.Id, Guid.NewGuid(), GrantLevel.View);
        db.AddRange(workspace, board, grant, turn, ItemGroup.Create(tenant, board.Id, "Start", "amber", 0),
            new Company { TenantId = tenant, Name = "Customer" });
        await db.SaveChangesAsync();
        caller.Resolve(Guid.NewGuid(), owner, TenantRole.Member);
        Assert.Empty(await db.Set<Company>().ToListAsync());
        Assert.Empty(await desk.Mine.ToListAsync());
        caller.Resolve(tenant, Guid.NewGuid(), TenantRole.Member);
        Assert.Empty(await desk.Mine.ToListAsync());
        Assert.False(await desk.DecideAsync(turn.Id, true, default, "", ""));
        caller.Resolve(tenant, owner, TenantRole.Member);
        Assert.False(await desk.DecideAsync(turn.Id, false, board.Id, "Title", "Edited"));
        db.Remove(grant);
        await db.SaveChangesAsync();
        Assert.True(await desk.DecideAsync(turn.Id, false, board.Id, "Title", "Edited <text>"));
        Assert.False(await desk.DecideAsync(turn.Id, false, board.Id, "Duplicate", "Again"));
        Assert.Equal("Title", (await db.Items.SingleAsync()).Name);
        Assert.Equal("Edited &lt;text&gt;", (await db.Updates.SingleAsync()).BodyHtml);
    }
}
