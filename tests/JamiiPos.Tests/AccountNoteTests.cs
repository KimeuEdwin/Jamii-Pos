using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class AccountNoteTests
{
    [Fact]
    public void CustomerCreditNoteRefundsPaidInvoiceAndRestocksReturnedItemOnce()
    {
        using var fixture = new AccountFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId, paymentKes: 100);
        var invoiceLine = Assert.Single(invoice.Lines);

        var note = fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
            manager.UserId,
            invoice.DocumentId,
            CustomerInvoiceNoteType.Credit,
            30,
            "One item returned",
            "cash",
            [new CustomerReturnLineRequest(invoiceLine.DocumentLineId, 1)]));

        var updatedInvoice = fixture.Documents.GetDocument(invoice.DocumentId)!;
        Assert.StartsWith($"CN-{DateTime.Today:yyyy}-", note.NoteNumber);
        Assert.Equal(30, note.RefundAmountKes);
        Assert.Equal("cash", note.RefundMethod);
        Assert.Equal(30, updatedInvoice.CreditNotesKes);
        Assert.Equal(70, updatedInvoice.PaidKes);
        Assert.Equal(0, updatedInvoice.BalanceKes);
        Assert.Equal(79, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal(1, fixture.ReadInt32(
            "SELECT COUNT(*) FROM StockMovements WHERE MovementType = 'return';"));

        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 200);
        Assert.Equal(70, report.NetSalesKes);
        Assert.Equal(30, report.CustomerCreditNotesKes);
        Assert.Equal(270, report.CashExpectedKes);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
                manager.UserId,
                invoice.DocumentId,
                CustomerInvoiceNoteType.Credit,
                71,
                "Exceeds remaining invoice value",
                "cash",
                [])));

        Assert.Throws<InvalidOperationException>(() =>
            fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
                manager.UserId,
                invoice.DocumentId,
                CustomerInvoiceNoteType.Credit,
                10,
                "Return more than purchased",
                "cash",
                [new CustomerReturnLineRequest(invoiceLine.DocumentLineId, 2)])));

        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM CustomerInvoiceNotes;"));
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM Payments WHERE Direction = 'out';"));
        Assert.Equal(79, fixture.Users.GetStockQuantity(product.ProductId));
    }

    [Fact]
    public void CustomerDebitNoteRaisesBalanceAndCashiersCannotIssueNotes()
    {
        using var fixture = new AccountFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Users.CreateUser(manager.UserId, "Cashier", "4321", PosUserRole.Cashier);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
                cashier.UserId,
                invoice.DocumentId,
                CustomerInvoiceNoteType.Debit,
                20,
                "Additional delivery charge",
                null,
                [])));

        var note = fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
            manager.UserId,
            invoice.DocumentId,
            CustomerInvoiceNoteType.Debit,
            20,
            "Additional delivery charge",
            null,
            []));
        var updated = fixture.Documents.GetDocument(invoice.DocumentId)!;

        Assert.StartsWith($"DN-{DateTime.Today:yyyy}-", note.NoteNumber);
        Assert.Equal(20, updated.DebitNotesKes);
        Assert.Equal(120, updated.BalanceKes);
        Assert.Equal(0, note.RefundAmountKes);
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Payments;"));
    }

    [Fact]
    public void CustomerNotesCannotBePostedToAnAlreadyClosedBusinessDate()
    {
        using var fixture = new AccountFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId, paymentKes: 100);
        fixture.Reports.CloseDay(manager.UserId, DateTime.Today, 500, 600);

        Assert.Throws<InvalidOperationException>(() =>
            fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
                manager.UserId,
                invoice.DocumentId,
                CustomerInvoiceNoteType.Credit,
                30,
                "Credit after close",
                "cash",
                [])));

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM CustomerInvoiceNotes;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM Payments WHERE Direction = 'out';"));
    }

    [Fact]
    public void SupplierLedgerBalancesBillsNotesAndPaymentsAndTracksCashOutflow()
    {
        using var fixture = new AccountFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var openingStock = fixture.Users.GetStockQuantity(product.ProductId);
        var billNumber = fixture.SupplierAccounting.CreateBill(new CreateSupplierBillRequest(
            manager.UserId,
            supplier.SupplierId,
            "SUP-INV-44",
            DateOnly.FromDateTime(DateTime.Today),
            500,
            null,
            "Stock received separately"));

        var creditNumber = fixture.SupplierAccounting.CreateNote(new CreateSupplierAccountNoteRequest(
            manager.UserId,
            supplier.SupplierId,
            SupplierAccountNoteType.Credit,
            "SUP-CN-9",
            DateOnly.FromDateTime(DateTime.Today),
            80,
            "Supplier credit for returned goods",
            null,
            null));
        var debitNumber = fixture.SupplierAccounting.CreateNote(new CreateSupplierAccountNoteRequest(
            manager.UserId,
            supplier.SupplierId,
            SupplierAccountNoteType.Debit,
            "SUP-DN-2",
            DateOnly.FromDateTime(DateTime.Today),
            20,
            "Supplier surcharge",
            null,
            null));
        var cashPaymentNumber = fixture.SupplierAccounting.RecordPayment(new RecordSupplierPaymentRequest(
            manager.UserId,
            supplier.SupplierId,
            100,
            "cash",
            "CASH-01",
            null));
        var electronicPaymentNumber = fixture.SupplierAccounting.RecordPayment(new RecordSupplierPaymentRequest(
            manager.UserId,
            supplier.SupplierId,
            50,
            "bank transfer",
            "BANK-01",
            null));

        var account = Assert.Single(fixture.SupplierAccounting.FindAccounts(supplier.Name));
        var entries = fixture.SupplierAccounting.GetLedgerEntries(supplier.SupplierId);
        var report = fixture.Reports.GetReportWithOpeningFloat(DateTime.Today, 1000);

        Assert.StartsWith($"SB-{DateTime.Today:yyyy}-", billNumber);
        Assert.StartsWith($"SCN-{DateTime.Today:yyyy}-", creditNumber);
        Assert.StartsWith($"SDN-{DateTime.Today:yyyy}-", debitNumber);
        Assert.StartsWith($"SP-{DateTime.Today:yyyy}-", cashPaymentNumber);
        Assert.StartsWith($"SP-{DateTime.Today:yyyy}-", electronicPaymentNumber);
        Assert.Equal(500, account.BillsKes);
        Assert.Equal(80, account.CreditNotesKes);
        Assert.Equal(20, account.DebitNotesKes);
        Assert.Equal(150, account.PaymentsKes);
        Assert.Equal(290, account.BalanceKes);
        Assert.Equal(5, entries.Count);
        Assert.Contains(entries, entry => entry.EntryType == "credit note" && entry.BalanceEffectKes == -80);
        Assert.Contains(entries, entry => entry.EntryType == "debit note" && entry.BalanceEffectKes == 20);
        Assert.Equal(900, report.CashExpectedKes);
        Assert.Equal(1, fixture.ReadInt32("SELECT COUNT(*) FROM CashDrawerOutflows;"));
        Assert.Equal(openingStock, fixture.Users.GetStockQuantity(product.ProductId));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM WarehouseMovements;"));
    }

    [Fact]
    public void CashSupplierPaymentIsRejectedAfterDayCloseWithoutChangingLedger()
    {
        using var fixture = new AccountFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var supplier = fixture.CreateSupplier(manager.UserId);
        fixture.Reports.CloseDay(manager.UserId, DateTime.Today, 500, 500);

        Assert.Throws<InvalidOperationException>(() =>
            fixture.SupplierAccounting.RecordPayment(new RecordSupplierPaymentRequest(
                manager.UserId,
                supplier.SupplierId,
                100,
                "cash",
                null,
                null)));

        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM SupplierPayments;"));
        Assert.Equal(0, fixture.ReadInt32("SELECT COUNT(*) FROM CashDrawerOutflows;"));
    }

    private sealed class AccountFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosAccountNoteTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public AccountFixture()
        {
            Directory.CreateDirectory(_directory);
            _database = new SqliteDatabase(Path.Combine(_directory, "accounts.db"));
            _database.Initialize();
            Users = new PosStore(_database);
            Catalog = new ProductCatalogStore(_database);
            Documents = new SalesDocumentStore(_database);
            CustomerNotes = new CustomerInvoiceNoteStore(_database);
            SupplierDirectory = new SupplierStore(_database);
            SupplierAccounting = new SupplierAccountingStore(_database);
            Reports = new DailyReportStore(_database);
        }

        public PosStore Users { get; }
        public ProductCatalogStore Catalog { get; }
        public SalesDocumentStore Documents { get; }
        public CustomerInvoiceNoteStore CustomerNotes { get; }
        public SupplierStore SupplierDirectory { get; }
        public SupplierAccountingStore SupplierAccounting { get; }
        public DailyReportStore Reports { get; }

        public SalesDocumentSnapshot CreateInvoice(
            Guid managerUserId,
            Guid productId,
            long paymentKes = 0)
        {
            var request = new CreateSalesDocumentRequest(
                managerUserId,
                SalesDocumentType.Invoice,
                "Account Customer",
                "0712345678",
                null,
                null,
                null,
                [new SalesDocumentLineRequest(productId, 2, 0)],
                SaleDiscountKes: 0,
                InitialPaymentKes: paymentKes,
                InitialPaymentMethod: paymentKes > 0 ? "cash" : null);
            return Documents.Create(request);
        }

        public SupplierRecord CreateSupplier(Guid managerUserId) =>
            SupplierDirectory.Save(new SaveSupplierRequest(
                managerUserId,
                null,
                "Account Supplier",
                null,
                null,
                null,
                null,
                null));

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
