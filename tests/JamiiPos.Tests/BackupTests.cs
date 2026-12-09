using JamiiPos.Infrastructure.Backup;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class BackupTests
{
    [Fact]
    public void ManagerCanCreateAndValidateBackup()
    {
        using var fixture = new BackupFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var backupFile = Path.Combine(fixture.BackupDirectory, "manual.db");

        var result = fixture.Backups.CreateBackup(backupFile);

        Assert.True(File.Exists(result.BackupFilePath));
        Assert.True(result.SizeBytes > 0);
        fixture.Backups.SetBackupFolder(manager.UserId, fixture.BackupDirectory);
        Assert.Equal(fixture.BackupDirectory, fixture.Backups.GetBackupFolder());
    }

    [Fact]
    public void RestoreCreatesSafetyCopyAndReplacesData()
    {
        using var fixture = new BackupFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var backupFile = Path.Combine(fixture.BackupDirectory, "restore-source.db");
        fixture.Backups.CreateBackup(backupFile);

        fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        fixture.Backups.RestoreFromBackup(manager.UserId, backupFile);

        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM Users;"));
        Assert.Contains(
            Directory.GetFiles(Path.GetDirectoryName(fixture.DatabasePath)!,
                "JamiiPos-before-restore-*.db"),
            File.Exists);
    }

    [Fact]
    public void CashierCannotChangeFolderOrRestore()
    {
        using var fixture = new BackupFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Backups.SetBackupFolder(cashier.UserId, fixture.BackupDirectory));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Backups.RestoreFromBackup(cashier.UserId, fixture.DatabasePath));
    }

    [Fact]
    public void InvalidBackupFileIsRejected()
    {
        using var fixture = new BackupFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var invalidFile = Path.Combine(fixture.BackupDirectory, "invalid.db");
        File.WriteAllText(invalidFile, "not sqlite");

        Assert.Throws<InvalidDataException>(() =>
            fixture.Backups.RestoreFromBackup(manager.UserId, invalidFile));
    }

    private sealed class BackupFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosBackupTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public BackupFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "JamiiPos.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Users = new PosStore(_database);
            Backups = new BackupStore(_database);
        }

        public string BackupDirectory => _directory;
        public string DatabasePath { get; }
        public PosStore Users { get; }
        public BackupStore Backups { get; }

        public int ReadInt32(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(_directory, recursive: true);
        }
    }
}
