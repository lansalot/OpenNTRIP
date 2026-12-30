using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace OpenNTRIP.Web.Data;

/// <summary>
/// Repairs SQLite schema/history mismatches left by early builds of the BlockedTargets
/// migrations before EF's <c>MigrateAsync</c> runs:
/// - an existing table without the AsnName column (the column is added and both migrations marked applied);
/// - a table that is missing even though migration history claims it was applied (the history rows are
///   cleared so EF creates the table cleanly);
/// - a table already on the final schema with missing migration history rows.
/// Fresh databases and databases already on the final schema are left unchanged.
/// </summary>
public static class BlockedTargetSchemaRepair
{
    private const string CreateMigrationId = "20261230175158_AddBlockedTargets";
    private const string AsnNameMigrationId = "20261230180908_AddBlockedTargetAsnName";
    private const string LegacyMigrationId = "20261230175434_AddBlockedTargets";
    private const string ProductVersion = "10.0.16";

    public static async Task RepairAsync(CasterDbContext db, CancellationToken cancellationToken = default)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            var historyExists = await ScalarLongAsync(
                connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory'",
                cancellationToken) > 0;
            if (!historyExists)
            {
                return;
            }

            var tableExists = await ScalarLongAsync(
                connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'BlockedTargets'",
                cancellationToken) > 0;

            if (!tableExists)
            {
                // No table exists, so any history row for our migrations is stale (e.g. a DB that
                // recorded the migration ID without the table being created). Let EF apply them.
                await ExecuteAsync(
                    connection,
                    $"DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" IN ('{CreateMigrationId}', '{AsnNameMigrationId}', '{LegacyMigrationId}')",
                    cancellationToken);
                return;
            }

            var hasAsnName = false;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA table_info('BlockedTargets')";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (string.Equals(reader.GetString(1), "AsnName", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAsnName = true;
                        break;
                    }
                }
            }

            if (!hasAsnName)
            {
                await ExecuteAsync(
                    connection,
                    "ALTER TABLE \"BlockedTargets\" ADD \"AsnName\" TEXT NULL",
                    cancellationToken);
            }

            // The table is now on the final schema; mark both migrations applied so EF does not
            // try to create the table or add the column again.
            await ExecuteAsync(
                connection,
                $"INSERT OR IGNORE INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{CreateMigrationId}', '{ProductVersion}')",
                cancellationToken);
            await ExecuteAsync(
                connection,
                $"INSERT OR IGNORE INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{AsnNameMigrationId}', '{ProductVersion}')",
                cancellationToken);
        }
        finally
        {
            if (openedHere)
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    private static async Task<long> ScalarLongAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null or DBNull ? 0 : Convert.ToInt64(result);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
