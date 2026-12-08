using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class ProductCatalogTests
{
    [Fact]
    public void NewProductGetsStableIdAndOpeningStockHistory()
    {
        using var fixture = new CatalogFixture();

        var product = fixture.Store.SaveProduct(new SaveProductRequest(
            ProductId: null,
            Name: "Test A4 Notebook",
            Category: "stationery",
            Barcode: "TEST-CAT-001",
            PurchasePriceKes: 40,
            SellingPriceKes: 60,
            ReorderLevel: 5,
            TracksStock: true,
            SupplierName: "Test supplier",
            OpeningStockQuantity: 12));

        Assert.NotEqual(Guid.Empty, product.ProductId);
        Assert.Equal(12, product.StockQuantity);
        Assert.Equal("Test supplier", product.SupplierName);
        Assert.Single(fixture.Store.FindProducts("TEST-CAT-001"));
        Assert.Equal(
            1,
            fixture.ReadInt32(
                "SELECT COUNT(*) FROM StockMovements WHERE ProductId = $productId AND MovementType = 'opening_balance';",
                product.ProductId));
    }

    [Fact]
    public void EditingProductKeepsItsIdAndDoesNotChangeStock()
    {
        using var fixture = new CatalogFixture();
        var original = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));

        var updated = fixture.Store.SaveProduct(new SaveProductRequest(
            original.ProductId,
            "A4 Exercise Book 96 Pages Updated",
            "stationery",
            original.Barcode,
            38,
            55,
            18,
            TracksStock: true,
            "East Africa Paper Suppliers",
            OpeningStockQuantity: null));

        Assert.Equal(original.ProductId, updated.ProductId);
        Assert.Equal("A4 Exercise Book 96 Pages Updated", updated.Name);
        Assert.Equal(original.StockQuantity, updated.StockQuantity);
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE ProductId = $productId;", original.ProductId));
    }

    [Fact]
    public void CannotDisableTrackingWhileProductStillHasStock()
    {
        using var fixture = new CatalogFixture();
        var product = Assert.Single(fixture.Store.FindProducts("JB-STAT-001"));

        Assert.Throws<InvalidOperationException>(() =>
            fixture.Store.SaveProduct(new SaveProductRequest(
                product.ProductId,
                product.Name,
                product.Category,
                product.Barcode,
                product.PurchasePriceKes,
                product.SellingPriceKes,
                product.ReorderLevel,
                TracksStock: false,
                product.SupplierName,
                OpeningStockQuantity: null)));

        Assert.Equal(80, Assert.Single(fixture.Store.FindProducts("JB-STAT-001")).StockQuantity);
    }

    [Fact]
    public void DuplicateBarcodeRollsBackNewSupplierCreation()
    {
        using var fixture = new CatalogFixture();
        fixture.Store.SaveProduct(new SaveProductRequest(
            ProductId: null,
            Name: "First test item",
            Category: "stationery",
            Barcode: "DUPLICATE-TEST-CODE",
            PurchasePriceKes: 10,
            SellingPriceKes: 20,
            ReorderLevel: 0,
            TracksStock: true,
            SupplierName: null,
            OpeningStockQuantity: 0));

        Assert.Throws<SqliteException>(() =>
            fixture.Store.SaveProduct(new SaveProductRequest(
                ProductId: null,
                Name: "Second test item",
                Category: "stationery",
                Barcode: "DUPLICATE-TEST-CODE",
                PurchasePriceKes: 10,
                SellingPriceKes: 20,
                ReorderLevel: 0,
                TracksStock: true,
                SupplierName: "Supplier should roll back",
                OpeningStockQuantity: 0)));

        Assert.Equal(
            0,
            fixture.ReadInt32("SELECT COUNT(*) FROM Suppliers WHERE Name = 'Supplier should roll back';"));
    }

    private sealed class CatalogFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosCatalogTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public CatalogFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "catalog.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new ProductCatalogStore(_database);
        }

        public string DatabasePath { get; }
        public ProductCatalogStore Store { get; }

        public int ReadInt32(string sql, Guid? productId = null)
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

            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
