using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Database;

public sealed class SqliteDatabase
{
    private readonly string _connectionString;
    private readonly string _databasePath;

    public SqliteDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        _databasePath = fullPath;
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public static SqliteDatabase CreateDefault()
    {
        var configuredPath = Environment.GetEnvironmentVariable("JAMII_POS_DATABASE_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return new SqliteDatabase(configuredPath);
        }

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JamiiBooksellers");
        return new SqliteDatabase(Path.Combine(directory, "JamiiPos.db"));
    }

    public void Initialize(bool seedSampleProducts = true)
    {
        using var connection = OpenConnection();
        using (var journalMode = connection.CreateCommand())
        {
            journalMode.CommandText = "PRAGMA journal_mode = WAL;";
            journalMode.ExecuteNonQuery();
        }

        using (var createMigrations = connection.CreateCommand())
        {
            createMigrations.CommandText = """
                CREATE TABLE IF NOT EXISTS SchemaMigrations (
                    MigrationId TEXT NOT NULL PRIMARY KEY,
                    AppliedUtc TEXT NOT NULL
                );
                """;
            createMigrations.ExecuteNonQuery();
        }

        ApplyEmbeddedMigrations(connection);
        if (seedSampleProducts)
        {
            SampleDataSeeder.SeedProductsIfEmpty(connection);
        }
    }

    public int GetProductCount()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Products;";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public string DatabasePath => _databasePath;

    internal SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void ApplyEmbeddedMigrations(SqliteConnection connection)
    {
        var migrations = typeof(SqliteDatabase).Assembly
            .GetManifestResourceNames()
            .Where(name => name.Contains(".Database.Migrations.", StringComparison.Ordinal)
                && name.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal);

        foreach (var migrationName in migrations)
        {
            var migrationId = Path.GetFileNameWithoutExtension(migrationName);
            using (var check = connection.CreateCommand())
            {
                check.CommandText = "SELECT 1 FROM SchemaMigrations WHERE MigrationId = $id;";
                check.Parameters.AddWithValue("$id", migrationId);
                if (check.ExecuteScalar() is not null)
                {
                    continue;
                }
            }

            using var stream = typeof(SqliteDatabase).Assembly.GetManifestResourceStream(migrationName)
                ?? throw new InvalidOperationException($"Could not load database migration '{migrationName}'.");
            using var reader = new StreamReader(stream);
            var sql = reader.ReadToEnd();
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
                    VALUES ($id, $appliedUtc);
                    """;
                record.Parameters.AddWithValue("$id", migrationId);
                record.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O"));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }
}
