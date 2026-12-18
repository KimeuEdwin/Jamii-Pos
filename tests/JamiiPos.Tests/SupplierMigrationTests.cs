using System.Globalization;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class SupplierMigrationTests
{
    [Fact]
    public void SupplierPurchasingMigrationPreservesExistingWarehouseMovementHistory()
    {
        using var fixture = new MigrationFixture();
        fixture.ApplyMigrationsBeforeSupplierPurchasing();
        var managerId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        fixture.InsertExistingWarehouseHistory(managerId, productId, supplierId, transferId);

        var database = new SqliteDatabase(fixture.DatabasePath);
        database.Initialize();
        var movements = new WarehouseInventoryStore(database).GetRecentMovements();

        Assert.Equal(2, movements.Count);
        Assert.Contains(movements, movement =>
            movement.MovementType == "supplier_receipt"
            && movement.QuantityDelta == 10
            && movement.Reference == "OLD-INVOICE");
        Assert.Contains(movements, movement =>
            movement.MovementType == "transfer_to_store"
            && movement.QuantityDelta == -2
            && movement.Reference!.Contains("OLD-TRANSFER", StringComparison.Ordinal));
        using var connection = fixture.OpenConnection();
        using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA foreign_key_check;";
        using var reader = check.ExecuteReader();
        Assert.False(reader.Read());
    }

    private sealed class MigrationFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosSupplierMigrationTests",
            Guid.NewGuid().ToString("N"));

        public MigrationFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "supplier-migration.db");
        }

        public string DatabasePath { get; }

        public void ApplyMigrationsBeforeSupplierPurchasing()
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
                    CREATE TABLE SchemaMigrations (
                        MigrationId TEXT NOT NULL PRIMARY KEY,
                        AppliedUtc TEXT NOT NULL
                    );
                    """;
                createMigrations.ExecuteNonQuery();
            }

            var migrations = typeof(SqliteDatabase).Assembly
                .GetManifestResourceNames()
                .Where(name => name.Contains(".Database.Migrations.", StringComparison.Ordinal)
                    && name.EndsWith(".sql", StringComparison.Ordinal)
                    && !name.EndsWith(".006_SupplierPurchasing.sql", StringComparison.Ordinal))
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
                    record.Parameters.AddWithValue("$appliedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    record.ExecuteNonQuery();
                }

                transaction.Commit();
            }
        }

        public void InsertExistingWarehouseHistory(
            Guid managerId,
            Guid productId,
            Guid supplierId,
            Guid transferId)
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

            using (var supplier = connection.CreateCommand())
            {
                supplier.Transaction = transaction;
                supplier.CommandText = """
                    INSERT INTO Suppliers (SupplierId, Name)
                    VALUES ($supplierId, 'Migration Supplier');
                    """;
                supplier.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
                supplier.ExecuteNonQuery();
            }

            using (var product = connection.CreateCommand())
            {
                product.Transaction = transaction;
                product.CommandText = """
                    INSERT INTO Products (
                        ProductId, Name, Category, PurchasePriceKes, SellingPriceKes,
                        StockQuantity, ReorderLevel, TracksStock, SupplierId
                    )
                    VALUES ($productId, 'Migration Product', 'paper', 20, 30, 8, 2, 1, $supplierId);
                    """;
                product.Parameters.AddWithValue("$productId", productId.ToString("D"));
                product.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
                product.ExecuteNonQuery();
            }

            using (var transfer = connection.CreateCommand())
            {
                transfer.Transaction = transaction;
                transfer.CommandText = """
                    INSERT INTO WarehouseTransfers (TransferId, OccurredUtc, UserId, Reference)
                    VALUES ($transferId, $occurredUtc, $userId, 'OLD-TRANSFER');
                    """;
                transfer.Parameters.AddWithValue("$transferId", transferId.ToString("D"));
                transfer.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                transfer.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                transfer.ExecuteNonQuery();
            }

            using (var receiptMovement = connection.CreateCommand())
            {
                receiptMovement.Transaction = transaction;
                receiptMovement.CommandText = """
                    INSERT INTO WarehouseMovements (
                        WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                        MovementType, Reason, UserId, SupplierId, SupplierReference, UnitCostKes
                    )
                    VALUES (
                        $movementId, $productId, $occurredUtc, 10, 'supplier_receipt',
                        'Prior receipt', $userId, $supplierId, 'OLD-INVOICE', 20
                    );
                    """;
                receiptMovement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                receiptMovement.Parameters.AddWithValue("$productId", productId.ToString("D"));
                receiptMovement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                receiptMovement.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                receiptMovement.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
                receiptMovement.ExecuteNonQuery();
            }

            using (var transferMovement = connection.CreateCommand())
            {
                transferMovement.Transaction = transaction;
                transferMovement.CommandText = """
                    INSERT INTO WarehouseMovements (
                        WarehouseMovementId, ProductId, OccurredUtc, QuantityDelta,
                        MovementType, Reason, UserId, TransferId
                    )
                    VALUES (
                        $movementId, $productId, $occurredUtc, -2, 'transfer_to_store',
                        'Transferred to Main Store', $userId, $transferId
                    );
                    """;
                transferMovement.Parameters.AddWithValue("$movementId", Guid.NewGuid().ToString("D"));
                transferMovement.Parameters.AddWithValue("$productId", productId.ToString("D"));
                transferMovement.Parameters.AddWithValue("$occurredUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                transferMovement.Parameters.AddWithValue("$userId", managerId.ToString("D"));
                transferMovement.Parameters.AddWithValue("$transferId", transferId.ToString("D"));
                transferMovement.ExecuteNonQuery();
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
            Directory.Delete(_directory, recursive: true);
        }
    }
}
