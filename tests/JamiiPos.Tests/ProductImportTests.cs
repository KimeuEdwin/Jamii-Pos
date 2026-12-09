using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Xunit;

namespace JamiiPos.Tests;

public sealed class ProductImportTests
{
    [Fact]
    public void CsvPreviewFlagsInvalidCategoryAndValidRows()
    {
        using var fixture = new ImportFixture();
        var file = fixture.WriteFile(
            "products.csv",
            """
            Name,Category,Barcode,PurchasePriceKes,SellingPriceKes,StockQuantity,ReorderLevel,TracksStock,SupplierName,ProductId
            Valid notebook,stationery,IMPORT-001,30,50,10,3,true,Test Supplier,
            Bad item,wrong,IMPORT-002,20,40,5,2,true,Test Supplier,
            """);

        var preview = fixture.Store.PreviewCsv(file);

        Assert.Equal(2, preview.Rows.Count);
        Assert.Equal(1, preview.ValidRowCount);
        Assert.Equal(1, preview.ErrorRowCount);
        Assert.Null(preview.Rows[0].Error);
        Assert.Contains("Category", preview.Rows[1].Error);
    }

    [Fact]
    public void CsvImportAddsProductAndUpdatesExistingBarcode()
    {
        using var fixture = new ImportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var file = fixture.WriteFile(
            "products.csv",
            """
            Name,Category,Barcode,PurchasePriceKes,SellingPriceKes,StockQuantity,ReorderLevel,TracksStock,SupplierName,ProductId
            Imported workbook,books,IMPORT-NEW,200,300,25,5,true,Imported Supplier,
            A4 Exercise Book 96 Pages Updated,stationery,JB-STAT-001,36,52,80,20,true,East Africa Paper Suppliers,
            """);
        var preview = fixture.Store.PreviewCsv(file);

        var result = fixture.Store.Import(
            manager.UserId,
            preview.Rows.Where(row => row.Error is null).ToList());

        Assert.Equal(1, result.AddedCount);
        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal("Imported workbook", Assert.Single(fixture.Catalog.FindProducts("IMPORT-NEW")).Name);
        var updated = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        Assert.Equal("A4 Exercise Book 96 Pages Updated", updated.Name);
        Assert.Equal(52, updated.SellingPriceKes);
    }

    [Fact]
    public void MissingRequiredColumnIsReportedAsFileError()
    {
        using var fixture = new ImportFixture();
        var file = fixture.WriteFile(
            "bad.csv",
            "Name,Category,SellingPriceKes\nNotebook,stationery,50\n");

        Assert.Throws<InvalidDataException>(() => fixture.Store.PreviewCsv(file));
    }

    [Fact]
    public void ImportRequiresActiveManager()
    {
        using var fixture = new ImportFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.Import(cashier.UserId, []));
    }

    private sealed class ImportFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosImportTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public ImportFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "import.db");
            _database = new SqliteDatabase(DatabasePath);
            _database.Initialize();
            Store = new ProductImportStore(_database);
            Users = new PosStore(_database);
            Catalog = new ProductCatalogStore(_database);
        }

        public string DatabasePath { get; }
        public ProductImportStore Store { get; }
        public PosStore Users { get; }
        public ProductCatalogStore Catalog { get; }

        public string WriteFile(string name, string content)
        {
            var path = Path.Combine(_directory, name);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
