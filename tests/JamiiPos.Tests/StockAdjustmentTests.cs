using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class StockAdjustmentTests
{
    [Fact]
    public void DamageAdjustmentUpdatesQuantityAndRecordsManagerReason()
    {
        using var fixture = new AdjustmentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        var result = fixture.Store.Adjust(new AdjustStockRequest(
            manager.UserId,
            product.ProductId,
            QuantityDelta: -2,
            StockAdjustmentType.Damaged,
            "Two notebooks had water damage"));

        Assert.Equal(80, result.PreviousStock);
        Assert.Equal(78, result.NewStock);
        Assert.Equal(78, Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001")).StockQuantity);
        Assert.Equal(
            1,
            fixture.ReadInt32(
                """
                SELECT COUNT(*) FROM StockMovements
                WHERE ProductId = $productId AND QuantityDelta = -2
                    AND MovementType = 'adjustment'
                    AND Reason = 'Damaged: Two notebooks had water damage'
                    AND UserId = $userId;
                """,
                product.ProductId,
                manager.UserId));
    }

    [Fact]
    public void CannotAdjustStockBelowZeroOrRemoveStockUsingPositiveDamageAdjustment()
    {
        using var fixture = new AdjustmentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        Assert.Throws<InvalidOperationException>(() =>
        {
            fixture.Store.Adjust(new AdjustStockRequest(
                manager.UserId,
                product.ProductId,
                QuantityDelta: -81,
                StockAdjustmentType.Lost,
                "Attempt to remove more than available"));
        });

        Assert.Throws<ArgumentException>(() =>
        {
            fixture.Store.Adjust(new AdjustStockRequest(
                manager.UserId,
                product.ProductId,
                QuantityDelta: 1,
                StockAdjustmentType.Damaged,
                "Damaged items cannot add stock"));
        });

        Assert.Equal(80, Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001")).StockQuantity);
        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'adjustment';"));
    }

    [Fact]
    public void StockCountCorrectionIsIncludedInLowStockList()
    {
        using var fixture = new AdjustmentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));

        fixture.Store.Adjust(new AdjustStockRequest(
            manager.UserId,
            product.ProductId,
            QuantityDelta: -60,
            StockAdjustmentType.StockCountCorrection,
            "Physical count found twenty books"));

        var lowStockProduct = Assert.Single(
            fixture.Catalog.FindLowStockProducts(),
            item => item.ProductId == product.ProductId);
        Assert.Equal(20, lowStockProduct.StockQuantity);
        Assert.Equal(20, lowStockProduct.ReorderLevel);
        Assert.DoesNotContain(
            fixture.Catalog.FindLowStockProducts(),
            item => item.Category == "services");
    }

    [Fact]
    public void CashierAndNonTrackedServicesCannotBeAdjusted()
    {
        using var fixture = new AdjustmentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var service = Assert.Single(fixture.Catalog.FindProducts("JB-SERVICE-001"));

        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            fixture.Store.Adjust(new AdjustStockRequest(
                cashier.UserId,
                product.ProductId,
                -1,
                StockAdjustmentType.Damaged,
                "Cashier must not adjust stock"));
        });

        Assert.Throws<InvalidOperationException>(() =>
        {
            fixture.Store.Adjust(new AdjustStockRequest(
                manager.UserId,
                service.ProductId,
                1,
                StockAdjustmentType.StockCountCorrection,
                "Service has no stock"));
        });

        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'adjustment';"));
    }

    private sealed class AdjustmentFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosStockAdjustmentTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public AdjustmentFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "adjustments.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new StockAdjustmentStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Users = new PosStore(_database);
        }

        public string DatabasePath { get; }
        public StockAdjustmentStore Store { get; }
        public ProductCatalogStore Catalog { get; }
        public PosStore Users { get; }

        public int ReadInt32(string sql, Guid? productId = null, Guid? userId = null)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            if (productId is not null)
            {
                command.Parameters.AddWithValue("$productId", productId.Value.ToString("D"));
            }

            if (userId is not null)
            {
                command.Parameters.AddWithValue("$userId", userId.Value.ToString("D"));
            }

            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
