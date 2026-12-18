using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class DirectoryMigrationTests
{
    [Fact]
    public void BankAndCustomerMigrationLinksExistingRecordsWithoutChangingSnapshots()
    {
        using var fixture = new LegacyDirectoryFixture();
        fixture.ApplyMigrationsBeforeDirectory();
        var managerId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var bankingId = Guid.NewGuid();
        fixture.InsertLegacyRecords(managerId, documentId, bankingId);

        new SqliteDatabase(fixture.DatabasePath).Initialize();

        using var connection = fixture.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.CustomerName, d.CustomerPhone, c.Name, c.Phone, b.BankAccountLabel,
                a.AccountName, a.IsActive, c.CustomerId, d.CustomerId
            FROM SalesDocuments d
            JOIN Customers c ON c.CustomerId = d.CustomerId
            JOIN CashBankings b ON b.BankingId = $bankingId
            JOIN BankAccounts a ON a.BankAccountId = b.BankAccountId
            WHERE d.DocumentId = $documentId;
            """;
        command.Parameters.AddWithValue("$bankingId", bankingId.ToString("D"));
        command.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal("Legacy Customer", reader.GetString(0));
        Assert.Equal("0700123456", reader.GetString(1));
        Assert.Equal(reader.GetString(0), reader.GetString(2));
        Assert.Equal(reader.GetString(1), reader.GetString(3));
        Assert.Equal("Legacy Bank Account", reader.GetString(4));
        Assert.Equal(reader.GetString(4), reader.GetString(5));
        Assert.Equal(1, reader.GetInt32(6));
        Assert.Equal(reader.GetString(7), reader.GetString(8));
    }

    private sealed class LegacyDirectoryFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosDirectoryMigrationTests",
            Guid.NewGuid().ToString("N"));

        public LegacyDirectoryFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "legacy-directory.db");
        }

        public string DatabasePath { get; }

        public void ApplyMigrationsBeforeDirectory()
        {
            using var connection = OpenConnection();
            using (var journalMode = connection.CreateCommand())
            {
                journalMode.CommandText = "PRAGMA journal_mode = WAL;";
                journalMode.ExecuteNonQuery();
            }

            using (var migrationsTable = connection.CreateCommand())
            {
                migrationsTable.CommandText = """
                    CREATE TABLE SchemaMigrations (
                        MigrationId TEXT NOT NULL PRIMARY KEY,
                        AppliedUtc TEXT NOT NULL
                    );
                    """;
                migrationsTable.ExecuteNonQuery();
            }

            var migrations = typeof(SqliteDatabase).Assembly
                .GetManifestResourceNames()
                .Where(name => name.Contains(".Database.Migrations.", StringComparison.Ordinal)
                    && name.EndsWith(".sql", StringComparison.Ordinal)
                    && !name.EndsWith(".009_BankAccountsAndCustomers.sql", StringComparison.Ordinal))
                .OrderBy(name => name, StringComparer.Ordinal);
            foreach (var migrationName in migrations)
            {
                using var stream = typeof(SqliteDatabase).Assembly.GetManifestResourceStream(migrationName)
                    ?? throw new InvalidOperationException($"Could not load migration '{migrationName}'.");
                using var reader = new StreamReader(stream);
                var sql = reader.ReadToEnd();
                var migrationId = Path.GetFileNameWithoutExtension(migrationName);
                using var transaction = connection.BeginTransaction();
                using (var migration = connection.CreateCommand())
                {
                    migration.Transaction = transaction;
                    migration.CommandText = sql;
                    migration.ExecuteNonQuery();
                }

                using (var record = connection.CreateCommand())
                {
                    record.Transaction = transaction;
                    record.CommandText = """
                        INSERT INTO SchemaMigrations (MigrationId, AppliedUtc)
                        VALUES ($migrationId, $appliedUtc);
                        """;
                    record.Parameters.AddWithValue("$migrationId", migrationId);
                    record.Parameters.AddWithValue(
                        "$appliedUtc",
                        DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    record.ExecuteNonQuery();
                }

                transaction.Commit();
            }
        }

        public void InsertLegacyRecords(Guid managerId, Guid documentId, Guid bankingId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            using (var manager = connection.CreateCommand())
            {
                manager.Transaction = transaction;
                manager.CommandText = """
                    INSERT INTO Users (UserId, DisplayName, Role, PinSalt, PinHash)
                    VALUES ($userId, 'Migration Manager', 'manager', $salt, $hash);
                    """;
                manager.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                manager.Parameters.AddWithValue("$salt", new byte[16]);
                manager.Parameters.AddWithValue("$hash", new byte[32]);
                manager.ExecuteNonQuery();
            }

            using (var document = connection.CreateCommand())
            {
                document.Transaction = transaction;
                document.CommandText = """
                    INSERT INTO SalesDocuments (
                        DocumentId, DocumentNumber, DocumentType, CreatedUtc, BusinessDate,
                        CreatedByUserId, CustomerName, CustomerPhone, SubtotalKes,
                        LineDiscountKes, SaleDiscountKes, TotalKes
                    )
                    VALUES (
                        $documentId, 'QUO-2026-000001', 'quotation', $createdUtc, '2026-12-18',
                        $userId, 'Legacy Customer', '0700123456', 0, 0, 0, 0
                    );
                    """;
                document.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
                document.Parameters.AddWithValue(
                    "$createdUtc",
                    DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                document.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                document.ExecuteNonQuery();
            }

            using (var banking = connection.CreateCommand())
            {
                banking.Transaction = transaction;
                banking.CommandText = """
                    INSERT INTO CashBankings (
                        BankingId, BankingNumber, BankingDate, EnteredUtc, BusinessDate,
                        BankAccountLabel, AmountKes, RecordedByUserId
                    )
                    VALUES (
                        $bankingId, 'BK-2026-000001', '2026-12-18', $enteredUtc, '2026-12-18',
                        'Legacy Bank Account', 1000, $userId
                    );
                    """;
                banking.Parameters.AddWithValue("$bankingId", bankingId.ToString("D"));
                banking.Parameters.AddWithValue(
                    "$enteredUtc",
                    DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                banking.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                banking.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        public SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true
            }.ToString());
            connection.Open();
            return connection;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }
}
