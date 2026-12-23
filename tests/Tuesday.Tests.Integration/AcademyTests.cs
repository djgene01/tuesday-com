using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tuesday.Application.Tenancy;
using Tuesday.Domain.Tenancy;
using Tuesday.Infrastructure.Persistence;
using Tuesday.Web;

namespace Tuesday.Tests.Integration;

public sealed class AcademyTests
{
    [Fact]
    public void PathsUseOnlyAccessibleLessons()
    {
        Assert.Empty(AcademyCatalog.For(null));
        Assert.All(AcademyCatalog.For(TenantRole.Guest), x => Assert.Equal("Partner", x.Path));
        Assert.Equal("viewer", Assert.Single(AcademyCatalog.For(TenantRole.Viewer)).Id);
        Assert.DoesNotContain(AcademyCatalog.For(TenantRole.Member), x => x.Path == "Leadership");
        Assert.Contains(AcademyCatalog.For(TenantRole.Admin), x => x.Id == "report");
        foreach (var role in Enum.GetValues<TenantRole>())
        {
            var lessons = AcademyCatalog.For(role);
            Assert.NotEmpty(lessons);
            Assert.Equal(lessons.Length, lessons.DistinctBy(x => x.Id).Count());
            foreach (var lesson in lessons)
            {
                Assert.InRange(lesson.Correct, 0, lesson.Options.Length - 1);
                if (lesson.Clip is int index) Assert.InRange(index, 0, AcademyCatalog.Chapters.Length - 1);
            }
        }
    }

    [Fact]
    public async Task UpgradeAndSaveIsolateUsersAndKeepCompletionWhenPlayerPauses()
    {
        await using var sql = new SqliteConnection("Data Source=:memory:");
        await sql.OpenAsync();
        var ctx = new TenantContext();
        var options = new DbContextOptionsBuilder<TuesdayDbContext>().UseSqlite(sql).Options;
        await using var db = new TuesdayDbContext(options, ctx);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE items (Id TEXT, Seq INTEGER);
            INSERT INTO items VALUES ('before', 12);
            PRAGMA user_version = 1;
            """);
        await SingleHostDatabase.PrepareAsync(db);
        await using var check = sql.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, await check.ExecuteScalarAsync());
        var school = new AcademyService(db, ctx);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        ctx.Resolve(tenant, user, TenantRole.Member);
        await school.SaveAsync("welcome", 79, default);
        await school.SaveAsync("welcome", null, default);
        Assert.Equal(79, (await school.Mine.SingleAsync()).Seconds);
        await school.SaveAsync("welcome", 115, default);
        await SingleHostDatabase.PrepareAsync(db);
        Assert.True((await school.Mine.SingleAsync()).Completed);
        Assert.Equal(115, (await school.Mine.SingleAsync()).Seconds);
        Assert.Equal(12, await db.Database.SqlQueryRaw<int>("SELECT Seq AS Value FROM items").SingleAsync());
        ctx.Resolve(tenant, Guid.NewGuid(), TenantRole.Member);
        Assert.False(await school.Mine.AnyAsync());
        ctx.Resolve(Guid.NewGuid(), user, TenantRole.Guest);
        Assert.False(await school.Mine.AnyAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => school.SaveAsync("welcome", 0, default));
        await school.SaveAsync("partner", null, default);
        Assert.Equal("partner", (await school.Mine.SingleAsync()).Lesson);
    }

    [Fact]
    public void PostgresSchemaIncludesAcademyWithoutPendingChanges()
    {
        using var db = new TuesdayDbContextFactory().CreateDbContext([]);
        Assert.Contains(db.Database.GetMigrations(), name => name.EndsWith("_AcademyProgress", StringComparison.Ordinal));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
