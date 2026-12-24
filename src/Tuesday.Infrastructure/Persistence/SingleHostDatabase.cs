using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Tuesday.Infrastructure.Persistence;

public sealed class SingleHostDatabase(string connectionString) : IDbConnectionFactory
{
    public async Task<DbConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            await db.OpenAsync(cancellationToken);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    public static async Task PrepareAsync(TuesdayDbContext db)
    {
        // The Postgres migration chain isn't portable. Version this schema separately.
        await db.Database.EnsureCreatedAsync();
        await using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(await check.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        if (version is not (0 or 1)) throw new InvalidOperationException("Unknown single-host database version.");
        // The academy is an independent extension. Keep the core at v1 so the old
        // release can still start during a host rollback and ignore this table.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS academy_progress (
                TenantId TEXT NOT NULL, UserId TEXT NOT NULL, Lesson TEXT NOT NULL,
                Completed INTEGER NOT NULL, Seconds INTEGER NOT NULL,
                PRIMARY KEY (TenantId, UserId, Lesson)
            );
            CREATE TABLE IF NOT EXISTS marketing_visuals (
                Id TEXT NOT NULL PRIMARY KEY, TenantId TEXT NOT NULL, OwnerId TEXT NOT NULL,
                Agent TEXT NOT NULL, Prompt TEXT NOT NULL, Shape TEXT NOT NULL, Quality TEXT NOT NULL,
                PostId TEXT NULL, TurnId TEXT NULL, Created INTEGER NOT NULL, Started INTEGER NULL,
                State INTEGER NOT NULL, Error TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_marketing_visuals_TenantId_OwnerId_Created
                ON marketing_visuals (TenantId, OwnerId, Created);
            CREATE INDEX IF NOT EXISTS IX_marketing_visuals_State_Created ON marketing_visuals (State, Created);
            CREATE TABLE IF NOT EXISTS integration_settings (
                TenantId TEXT NOT NULL, Provider TEXT NOT NULL, ProtectedData TEXT NOT NULL,
                Revision INTEGER NOT NULL, Updated TEXT NOT NULL, PRIMARY KEY (TenantId, Provider)
            );
            """);
        if (version == 1) return;
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS board_sequence (id INTEGER PRIMARY KEY, n INTEGER NOT NULL);
            INSERT OR IGNORE INTO board_sequence VALUES (1, 0);
            CREATE TRIGGER IF NOT EXISTS assign_board_sequence AFTER INSERT ON items WHEN NEW.Seq = 0
            BEGIN
                UPDATE board_sequence SET n = n + 1 WHERE id = 1;
                UPDATE items SET Seq = (SELECT n FROM board_sequence WHERE id = 1) WHERE Id = NEW.Id;
            END;
            PRAGMA user_version = 1;
            """);
        await transaction.CommitAsync();
    }
}
