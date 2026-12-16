using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class SalesDocumentTests
{
    [Fact]
    public void QuotationsAndProformasDoNotPostSalesOrReduceStock()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));

        var quotation = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Quotation,
            product.ProductId));
        var proforma = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.ProformaInvoice,
            product.ProductId));

        Assert.StartsWith($"Q-{DateTime.Today:yyyy}-", quotation.DocumentNumber);
        Assert.StartsWith($"PI-{DateTime.Today:yyyy}-", proforma.DocumentNumber);
        Assert.Equal(100, quotation.TotalKes);
        Assert.Equal(0, quotation.BalanceKes);
        Assert.Equal(80, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(2, fixture.ReadInt32("SELECT COUNT(*) FROM SalesDocuments;"));
    }

    [Fact]
    public void FinalInvoicePostsSaleAndStockWhileBalanceRemainsUnpaid()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));

        var invoice = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Invoice,
            product.ProductId));

        Assert.StartsWith($"INV-{DateTime.Today:yyyy}-", invoice.DocumentNumber);
        Assert.Equal(invoice.TotalKes, invoice.BalanceKes);
        Assert.Equal(0, invoice.PaidKes);
        Assert.Equal(78, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM Sales WHERE DocumentType = 'sale';"));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'sale';"));
    }

    [Fact]
    public void PartialInvoicePaymentsUpdateBalanceAndOnlyCashAffectsDrawer()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));
        var invoice = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Invoice,
            product.ProductId) with
        {
            InitialPaymentKes = 10,
            InitialPaymentMethod = "cash"
        });

        var afterCash = fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
            manager.UserId,
            invoice.DocumentId,
            30,
            "cash",
            null));
        var afterMpesa = fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
            manager.UserId,
            invoice.DocumentId,
            20,
            "M-Pesa",
            "MPESA-123"));

        Assert.Equal(60, afterMpesa.PaidKes);
        Assert.Equal(40, afterMpesa.BalanceKes);
        Assert.Equal(3, afterMpesa.Payments.Count);
        Assert.Contains(afterMpesa.Payments, payment => payment.Reference == "MPESA-123");
        Assert.Equal(40, afterCash.PaidKes);
        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 100);
        Assert.Equal(140, report.CashExpectedKes);
        Assert.Equal(100, afterCash.TotalKes);
    }

    [Fact]
    public void CorrectedInvoiceRestocksItemsRefundsByOriginalMethodAndClosesBalance()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));
        var invoice = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Invoice,
            product.ProductId));
        fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
            manager.UserId,
            invoice.DocumentId,
            30,
            "cash",
            null));
        fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
            manager.UserId,
            invoice.DocumentId,
            20,
            "M-Pesa",
            "MPESA-123"));

        var correction = fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
            manager.UserId,
            invoice.DocumentNumber,
            SaleCorrectionType.Void,
            "Customer cancelled"));

        var corrected = fixture.Documents.GetDocument(invoice.DocumentId)!;
        Assert.Equal(30, correction.RefundedCashKes);
        Assert.Equal(2, correction.RestockedItemCount);
        Assert.Equal(80, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal("corrected", corrected.Status);
        Assert.Equal(0, corrected.BalanceKes);
        Assert.Contains(corrected.Payments, payment =>
            payment.Direction == "out" && payment.Method == "cash" && payment.AmountKes == 30);
        Assert.Contains(corrected.Payments, payment =>
            payment.Direction == "out" && payment.Method == "M-Pesa" && payment.AmountKes == 20);
        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 100);
        Assert.Equal(0, report.GrossSalesKes);
        Assert.Equal(0, report.NetSalesKes);
        Assert.Empty(report.SalesByCategory);
        Assert.Throws<InvalidOperationException>(() =>
            fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
                manager.UserId,
                invoice.DocumentId,
                1,
                "cash",
                null)));
        Assert.Equal(
            100,
            report.CashExpectedKes);
    }

    [Fact]
    public void InvoicePaymentCannotExceedBalanceAndFailureDoesNotRecordPayment()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));
        var invoice = fixture.Documents.Create(fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Invoice,
            product.ProductId));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            fixture.Documents.RecordPayment(new RecordInvoicePaymentRequest(
                manager.UserId,
                invoice.DocumentId,
                invoice.TotalKes + 1,
                "cash",
                null)));

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Payments;"));
        Assert.Equal(invoice.TotalKes, fixture.Documents.GetDocument(invoice.DocumentId)!.BalanceKes);
    }

    [Fact]
    public void DocumentDiscountAboveCashierThresholdRequiresManagerPin()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));
        var request = fixture.CreateRequest(
            cashier.UserId,
            SalesDocumentType.Quotation,
            product.ProductId,
            quantity: 12) with
        {
            Lines = [new SalesDocumentLineRequest(product.ProductId, 12, 501)]
        };

        Assert.Throws<UnauthorizedAccessException>(() => fixture.Documents.Create(request));
        Assert.Throws<UnauthorizedAccessException>(() => fixture.Documents.Create(request with
        {
            ManagerApproverUserId = manager.UserId,
            ManagerApproverPin = "9999"
        }));

        var approved = fixture.Documents.Create(request with
        {
            ManagerApproverUserId = manager.UserId,
            ManagerApproverPin = "1234"
        });
        Assert.Equal(99, approved.TotalKes);
    }

    [Fact]
    public void InvoiceWithInsufficientStockDoesNotCreateDocumentOrSale()
    {
        using var fixture = new DocumentFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Users.SearchProducts("JB-STAT-001"));
        var request = fixture.CreateRequest(
            manager.UserId,
            SalesDocumentType.Invoice,
            product.ProductId,
            quantity: product.StockQuantity + 1);

        Assert.Throws<InvalidOperationException>(() => fixture.Documents.Create(request));

        Assert.Equal(80, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM SalesDocuments;"));
    }

    private sealed class DocumentFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosSalesDocumentTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public DocumentFixture()
        {
            Directory.CreateDirectory(_directory);
            _database = new SqliteDatabase(Path.Combine(_directory, "documents.db"));
            _database.Initialize();
            Users = new PosStore(_database);
            Documents = new SalesDocumentStore(_database);
            Reports = new DailyReportStore(_database);
            Corrections = new SaleCorrectionStore(_database);
        }

        public PosStore Users { get; }
        public SalesDocumentStore Documents { get; }
        public DailyReportStore Reports { get; }
        public SaleCorrectionStore Corrections { get; }

        public CreateSalesDocumentRequest CreateRequest(
            Guid userId,
            SalesDocumentType type,
            Guid productId,
            int quantity = 2) =>
            new(
                userId,
                type,
                "Test Customer",
                "0712345678",
                "Machakos",
                type == SalesDocumentType.Invoice
                    ? DateOnly.FromDateTime(DateTime.Today.AddDays(14))
                    : null,
                null,
                [new SalesDocumentLineRequest(productId, quantity, 0)],
                SaleDiscountKes: 0,
                InitialPaymentKes: 0,
                InitialPaymentMethod: null);

        public int ReadInt32(string sql)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = _database.DatabasePath }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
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
