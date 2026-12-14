using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Persistence;

namespace TokenGate.Api.Operations;

/// <summary>
/// On-demand backup and restore used by scripts/db-backup.ps1 and scripts/db-restore.ps1.
/// SQLite uses <c>VACUUM INTO</c> so the copy is consistent while the API is writing. SQL Server
/// uses <c>BACKUP DATABASE ... WITH COPY_ONLY</c>; managed offerings such as Azure SQL provide
/// automated backups and do not allow this command.
/// </summary>
public static class DatabaseOperations
{
    public static async Task BackupAsync(
        IServiceProvider services,
        string destination,
        bool force,
        CancellationToken cancellationToken = default)
    {
        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        var fullPath = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(fullPath) && !force)
        {
            throw new InvalidOperationException($"Backup target already exists: {fullPath}. Pass --force to replace it.");
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();

        if (db.Database.IsSqlite())
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            // VACUUM INTO takes a filename literal; the path is escaped below.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync(
                $"VACUUM INTO '{EscapeSqliteLiteral(fullPath)}';",
                cancellationToken);
#pragma warning restore EF1002
            await VerifySqliteAsync(fullPath, cancellationToken);
        }
        else
        {
            var database = db.Database.GetDbConnection().Database;
            // BACKUP DATABASE cannot be parameterized for the file or the database identifier.
#pragma warning disable EF1003
            await db.Database.ExecuteSqlRawAsync(
                $"BACKUP DATABASE {QuoteIdentifier(database)} TO DISK = N'{EscapeSqlLiteral(fullPath)}' " +
                "WITH COPY_ONLY, CHECKSUM, INIT;",
                cancellationToken);
#pragma warning restore EF1003
        }

        Console.WriteLine($"Backup written to {fullPath}");
    }

    public static async Task RestoreAsync(
        IServiceProvider services,
        string source,
        bool confirmed,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            throw new InvalidOperationException("Restore replaces the live database. Re-run with --yes to confirm.");
        }

        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        var fullPath = Path.GetFullPath(source);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Backup file not found.", fullPath);
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();

        if (db.Database.IsSqlite())
        {
            var configured = new SqliteConnectionStringBuilder(options.ConnectionString).DataSource;
            if (string.IsNullOrWhiteSpace(configured) || configured == ":memory:")
            {
                throw new InvalidOperationException("SQLite restore requires a file-backed Database:ConnectionString.");
            }

            var target = Path.GetFullPath(configured);
            if (File.Exists(fullPath) && fullPath.Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The backup file and the live database are the same file.");
            }

            // Verify the backup before overwriting the live file: a truncated or non-SQLite file
            // must not destroy the database it was meant to recover.
            await VerifySqliteAsync(fullPath, cancellationToken);

            await db.Database.CloseConnectionAsync();
            SqliteConnection.ClearAllPools();

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(fullPath, target, overwrite: true);
            DeleteIfExists(target + "-wal");
            DeleteIfExists(target + "-shm");

            await VerifySqliteAsync(target, cancellationToken);
            Console.WriteLine($"SQLite database restored to {target}");
            return;
        }

        var builder = new SqlConnectionStringBuilder(options.ConnectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new InvalidOperationException("SQL Server restore requires Database or Initial Catalog in the connection string.");
        }

        builder.InitialCatalog = "master";
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync(cancellationToken);

        await EnsureSqlServerBackupIsReadableAsync(master, fullPath, cancellationToken);

        var quoted = QuoteIdentifier(database);
        var script = $"""
            IF DB_ID(N'{EscapeSqlLiteral(database)}') IS NOT NULL
            BEGIN
                ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            END;
            RESTORE DATABASE {quoted} FROM DISK = N'{EscapeSqlLiteral(fullPath)}' WITH REPLACE, RECOVERY;
            ALTER DATABASE {quoted} SET MULTI_USER;
            """;

        await using var command = master.CreateCommand();
        command.CommandText = script;
        command.CommandTimeout = 600;
        await command.ExecuteNonQueryAsync(cancellationToken);
        Console.WriteLine($"SQL Server database {database} restored from {fullPath}");
    }

    private static async Task EnsureSqlServerBackupIsReadableAsync(
        SqlConnection connection,
        string path,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"RESTORE HEADERONLY FROM DISK = N'{EscapeSqlLiteral(path)}';";
        command.CommandTimeout = 60;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException($"The file is not a readable SQL Server backup: {path}");
        }
    }

    private static async Task VerifySqliteAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Backup was not written: {path}");
        }

        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var result = (string?)await command.ExecuteScalarAsync(cancellationToken);
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SQLite integrity check failed for {path}: {result}");
        }
    }

    private static string QuoteIdentifier(string value) => $"[{value.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string EscapeSqliteLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string EscapeSqlLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
