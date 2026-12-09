using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Backup;

public sealed class BackupStore
{
    private readonly SqliteDatabase _database;

    public BackupStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public string? GetBackupFolder()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM AppSettings WHERE Key = 'backup_folder';";
        var value = command.ExecuteScalar() as string;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public void SetBackupFolder(Guid managerUserId, string folder)
    {
        EnsureManager(managerUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var fullFolder = Path.GetFullPath(folder);
        Directory.CreateDirectory(fullFolder);

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AppSettings (Key, Value)
            VALUES ('backup_folder', $folder)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """;
        command.Parameters.AddWithValue("$folder", fullFolder);
        command.ExecuteNonQuery();
    }

    public BackupResult? RunDailyAutomaticBackup()
    {
        var folder = GetBackupFolder();
        if (folder is null)
        {
            return null;
        }

        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var fileName = $"JamiiPos-{today}.db";
        return CreateBackup(Path.Combine(folder, fileName));
    }

    public BackupResult CreateBackup(string backupFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupFilePath);
        var fullPath = Path.GetFullPath(backupFilePath);
        var folder = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new InvalidOperationException("A backup folder could not be determined.");
        }

        Directory.CreateDirectory(folder);
        var temporaryPath = fullPath + ".tmp";
        if (File.Exists(temporaryPath))
        {
            File.Delete(temporaryPath);
        }

        using (var source = _database.OpenConnection())
        using (var destination = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath,
                Mode = SqliteOpenMode.ReadWriteCreate
            }.ToString()))
        {
            destination.Open();
            source.BackupDatabase(destination);
        }

        ValidateBackup(temporaryPath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        File.Move(temporaryPath, fullPath);
        var createdUtc = DateTimeOffset.UtcNow;
        return new BackupResult(fullPath, createdUtc, new FileInfo(fullPath).Length);
    }

    public void RestoreFromBackup(Guid managerUserId, string backupFilePath)
    {
        EnsureManager(managerUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupFilePath);
        var fullPath = Path.GetFullPath(backupFilePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The selected backup file was not found.", fullPath);
        }

        ValidateBackup(fullPath);
        var databasePath = _database.DatabasePath;
        var databaseFolder = Path.GetDirectoryName(databasePath)
            ?? throw new InvalidOperationException("The database folder could not be determined.");
        Directory.CreateDirectory(databaseFolder);

        var safetyBackup = Path.Combine(
            databaseFolder,
            $"JamiiPos-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        CreateBackup(safetyBackup);

        var temporaryCopy = databasePath + ".restore.tmp";
        if (File.Exists(temporaryCopy))
        {
            File.Delete(temporaryCopy);
        }

        File.Copy(fullPath, temporaryCopy, overwrite: true);
        ValidateBackup(temporaryCopy);

        if (File.Exists(databasePath))
        {
            File.Delete(databasePath);
        }

        File.Move(temporaryCopy, databasePath);
        DeleteSideFiles(databasePath);
    }

    public IReadOnlyList<string> FindDailyBackups()
    {
        var folder = GetBackupFolder();
        if (folder is null || !Directory.Exists(folder))
        {
            return [];
        }

        return Directory.GetFiles(folder, "JamiiPos-*.db")
            .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void EnsureManager(Guid managerUserId)
    {
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(managerUserId));
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM Users
            WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active manager is required.");
        }
    }

    private static void ValidateBackup(string backupFilePath)
    {
        SqliteConnection connection;
        try
        {
            connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = backupFilePath,
                    Mode = SqliteOpenMode.ReadOnly
                }.ToString());
            connection.Open();
        }
        catch (SqliteException exception)
        {
            throw new InvalidDataException(
                "The selected file is not a valid Jamii POS SQLite backup.",
                exception);
        }

        using (connection)
        {
            try
            {
                using var quickCheck = connection.CreateCommand();
                quickCheck.CommandText = "PRAGMA quick_check;";
                var checkResult = quickCheck.ExecuteScalar() as string;
                if (!string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"The backup failed SQLite validation: {checkResult}");
                }

                using var products = connection.CreateCommand();
                products.CommandText = """
                    SELECT COUNT(*) FROM sqlite_master
                    WHERE type = 'table'
                        AND name IN ('Products', 'Sales', 'SaleLines', 'Payments', 'StockMovements');
                    """;
                var tableCount = Convert.ToInt32(products.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (tableCount != 5)
                {
                    throw new InvalidDataException("The selected file is not a Jamii POS database backup.");
                }
            }
            catch (SqliteException exception)
            {
                throw new InvalidDataException(
                    "The selected file is not a valid Jamii POS SQLite backup.",
                    exception);
            }
        }
    }

    private static void DeleteSideFiles(string databasePath)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sideFile = databasePath + suffix;
            if (File.Exists(sideFile))
            {
                File.Delete(sideFile);
            }
        }
    }
}
