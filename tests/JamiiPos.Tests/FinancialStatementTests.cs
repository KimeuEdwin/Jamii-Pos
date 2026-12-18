using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JamiiPos.Tests;

public sealed class FinancialStatementTests
{
    [Fact]
    public void CustomerAndSupplierStatementsCalculateRunningAndClosingBalances()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId, paymentKes: 40);
        var customer = Assert.Single(fixture.Customers.Find("Statement Customer"));
        fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
            manager.UserId,
            invoice.DocumentId,
            CustomerInvoiceNoteType.Credit,
            10,
            "Customer discount",
            null,
            []));
        fixture.CustomerNotes.Create(new CreateCustomerInvoiceNoteRequest(
            manager.UserId,
            invoice.DocumentId,
            CustomerInvoiceNoteType.Debit,
            5,
            "Delivery fee",
            null,
            []));

        var customerStatement = fixture.Statements.GetCustomerStatement(
            customer.CustomerId,
            DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today));

        Assert.Equal(invoice.TotalKes - 45, customerStatement.ClosingBalanceKes);
        Assert.Equal(4, customerStatement.Entries.Count);
        Assert.Contains(customerStatement.Entries, entry =>
            entry.EntryType == "payment" && entry.BalanceEffectKes == -40);
        Assert.Contains(customerStatement.Entries, entry =>
            entry.EntryType == "credit note" && entry.BalanceEffectKes == -10);
        Assert.Contains(customerStatement.Entries, entry =>
            entry.EntryType == "debit note" && entry.BalanceEffectKes == 5);
        Assert.Equal(
            customerStatement.OpeningBalanceKes
                + customerStatement.Entries.Sum(entry => entry.BalanceEffectKes),
            customerStatement.ClosingBalanceKes);

        var supplier = fixture.CreateSupplier(manager.UserId);
        fixture.SupplierAccounting.CreateBill(new CreateSupplierBillRequest(
            manager.UserId,
            supplier.SupplierId,
            "SUP-100",
            DateOnly.FromDateTime(DateTime.Today),
            500,
            null,
            null));
        fixture.SupplierAccounting.CreateNote(new CreateSupplierAccountNoteRequest(
            manager.UserId,
            supplier.SupplierId,
            SupplierAccountNoteType.Credit,
            "SUP-CN-100",
            DateOnly.FromDateTime(DateTime.Today),
            80,
            "Goods returned",
            null,
            null));
        fixture.SupplierAccounting.RecordPayment(new RecordSupplierPaymentRequest(
            manager.UserId,
            supplier.SupplierId,
            100,
            "bank transfer",
            "BANK-100",
            null));

        var supplierStatement = fixture.Statements.GetSupplierStatement(
            supplier.SupplierId,
            DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today));

        Assert.Equal(320, supplierStatement.ClosingBalanceKes);
        Assert.Equal(3, supplierStatement.Entries.Count);
        Assert.Contains(supplierStatement.Entries, entry =>
            entry.EntryType == "payment" && entry.BalanceEffectKes == -100);
        Assert.Contains(supplierStatement.Entries, entry =>
            entry.EntryType == "credit note" && entry.BalanceEffectKes == -80);
    }

    [Fact]
    public void InvoicesReuseSelectedAndMatchingCustomerDirectoryRecords()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var customer = fixture.Customers.Save(
        manager.UserId,
        null,
        "Directory Customer",
        "0711222333",
        "Machakos");
        var selectedInvoice = fixture.CreateInvoice(
        manager.UserId,
        product.ProductId,
        customer.Name,
        customer.Phone,
        customer.CustomerId);
        var matchedInvoice = fixture.CreateInvoice(
        manager.UserId,
        product.ProductId,
        customer.Name,
        customer.Phone);

        Assert.Equal(customer.CustomerId, fixture.GetDocumentCustomerId(selectedInvoice.DocumentId));
        Assert.Equal(customer.CustomerId, fixture.GetDocumentCustomerId(matchedInvoice.DocumentId));
        Assert.Single(fixture.Customers.Find("Directory Customer"));
    }

    [Fact]
    public void CustomerStatementCarriesOlderBalanceIntoSelectedPeriod()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId, paymentKes: 20);
        fixture.SetInvoiceBusinessDate(invoice, DateOnly.FromDateTime(DateTime.Today.AddDays(-1)));
        var customer = Assert.Single(fixture.Customers.Find("Statement Customer"));

        var statement = fixture.Statements.GetCustomerStatement(
            customer.CustomerId,
            DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today));

        Assert.Empty(statement.Entries);
        Assert.Equal(invoice.TotalKes - 20, statement.OpeningBalanceKes);
        Assert.Equal(statement.OpeningBalanceKes, statement.ClosingBalanceKes);
    }

    [Fact]
    public void CorrectedInvoiceAndRefundDoNotLeaveCustomerBalance()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var invoice = fixture.CreateInvoice(manager.UserId, product.ProductId, paymentKes: 100);
        fixture.Corrections.CorrectSale(new SaleCorrectionRequest(
            manager.UserId,
            fixture.GetReceiptNumber(invoice.SaleId!.Value),
            SaleCorrectionType.Void,
            "Customer cancelled"));
        var customer = Assert.Single(fixture.Customers.Find("Statement Customer"));

        var statement = fixture.Statements.GetCustomerStatement(
            customer.CustomerId,
            DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today));

        Assert.Equal(0, statement.ClosingBalanceKes);
        Assert.Contains(statement.Entries, entry =>
            entry.EntryType == "void" && entry.BalanceEffectKes == -invoice.TotalKes);
        Assert.Contains(statement.Entries, entry =>
            entry.Description == "Refund paid" && entry.BalanceEffectKes == invoice.TotalKes);
    }

    [Fact]
    public void ProductStatementCombinesMainStoreWarehouseReceiptsAndTransfers()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var product = Assert.Single(fixture.Catalog.FindProducts("JB-STAT-001"));
        var mainStoreOpening = product.StockQuantity;
        var warehouse = new WarehouseInventoryStore(fixture.Database);
        warehouse.Receive(new ReceiveWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            5,
            "Statement supplier",
            "WH-RECEIPT-1",
            30));
        warehouse.TransferToMainStore(new TransferWarehouseStockRequest(
            manager.UserId,
            product.ProductId,
            3,
            "WH-TRANSFER-1"));

        var statement = fixture.Statements.GetProductStatement(
            product.ProductId,
            DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.Today));

        Assert.Equal(0, statement.OpeningMainStoreQuantity);
        Assert.Equal(0, statement.OpeningWarehouseQuantity);
        Assert.Equal(mainStoreOpening + 3, statement.ClosingMainStoreQuantity);
        Assert.Equal(2, statement.ClosingWarehouseQuantity);
        Assert.Equal(4, statement.Entries.Count);
        Assert.Contains(statement.Entries, entry =>
            entry.Location == "Main Store" && entry.MovementType == "opening_balance"
                && entry.QuantityDelta == mainStoreOpening);
        Assert.Contains(statement.Entries, entry =>
            entry.Location == "Warehouse" && entry.QuantityDelta == 5);
        Assert.Contains(statement.Entries, entry =>
            entry.Location == "Main Store" && entry.QuantityDelta == 3);
        Assert.Contains(statement.Entries, entry =>
            entry.Location == "Warehouse" && entry.QuantityDelta == -3);
    }

    [Fact]
    public void BankingRecordsUseSelectedManagedBankAccountAndKeepItAsHistory()
    {
        using var fixture = new StatementFixture();
        var manager = fixture.Users.CreateInitialManager("Manager", "1234");
        var account = fixture.Bankings.CreateAccount(manager.UserId, "KCB Shop Account");
        var banking = fixture.Bankings.Record(new CreateCashBankingRequest(
            manager.UserId,
            DateOnly.FromDateTime(DateTime.Today),
            account.AccountName,
            1500,
            "SLIP-150",
            null,
            account.BankAccountId));

        Assert.Equal(account.AccountName, banking.BankAccountLabel);
        Assert.Contains(fixture.Bankings.FindAccounts(), item => item.BankAccountId == account.BankAccountId);

        fixture.Bankings.SetAccountActive(manager.UserId, account.BankAccountId, false);
        Assert.Throws<InvalidOperationException>(() =>
            fixture.Bankings.Record(new CreateCashBankingRequest(
                manager.UserId,
                DateOnly.FromDateTime(DateTime.Today),
                account.AccountName,
                100,
                null,
                null,
                account.BankAccountId)));
        Assert.Contains(
            fixture.Bankings.Find(DateOnly.FromDateTime(DateTime.Today)),
            item => item.BankAccountLabel == account.AccountName);
    }

    private sealed class StatementFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosFinancialStatementTests",
            Guid.NewGuid().ToString("N"));

        public StatementFixture()
        {
            Directory.CreateDirectory(_directory);
            Database = new SqliteDatabase(Path.Combine(_directory, "statements.db"));
            Database.Initialize();
            Users = new PosStore(Database);
            Catalog = new ProductCatalogStore(Database);
            Documents = new SalesDocumentStore(Database);
            Customers = new CustomerDirectoryStore(Database);
            CustomerNotes = new CustomerInvoiceNoteStore(Database);
            SupplierDirectory = new SupplierStore(Database);
            SupplierAccounting = new SupplierAccountingStore(Database);
            Statements = new FinancialStatementStore(Database);
            Bankings = new CashBankingStore(Database);
            Corrections = new SaleCorrectionStore(Database);
        }

        public SqliteDatabase Database { get; }
        public PosStore Users { get; }
        public ProductCatalogStore Catalog { get; }
        public SalesDocumentStore Documents { get; }
        public CustomerDirectoryStore Customers { get; }
        public CustomerInvoiceNoteStore CustomerNotes { get; }
        public SupplierStore SupplierDirectory { get; }
        public SupplierAccountingStore SupplierAccounting { get; }
        public FinancialStatementStore Statements { get; }
        public CashBankingStore Bankings { get; }
        public SaleCorrectionStore Corrections { get; }

        public SalesDocumentSnapshot CreateInvoice(
            Guid userId,
            Guid productId,
            string customerName = "Statement Customer",
            string customerPhone = "0700111222",
            Guid? customerId = null,
            long paymentKes = 0) =>
            Documents.Create(new CreateSalesDocumentRequest(
                userId,
                SalesDocumentType.Invoice,
                customerName,
                customerPhone,
                null,
                null,
                null,
                [new SalesDocumentLineRequest(productId, 2, 0)],
                SaleDiscountKes: 0,
                InitialPaymentKes: paymentKes,
                InitialPaymentMethod: paymentKes > 0 ? "cash" : null,
                CustomerId: customerId));

        public SupplierRecord CreateSupplier(Guid managerUserId) =>
            SupplierDirectory.Save(new SaveSupplierRequest(
                managerUserId,
                null,
                "Statement Supplier",
                null,
                null,
                null,
                null,
                null));

        public void SetInvoiceBusinessDate(SalesDocumentSnapshot invoice, DateOnly businessDate)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Database.DatabasePath,
                    ForeignKeys = true
                }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var document = connection.CreateCommand();
            document.Transaction = transaction;
            document.CommandText = "UPDATE SalesDocuments SET BusinessDate = $date WHERE DocumentId = $id;";
            document.Parameters.AddWithValue("$date", businessDate.ToString("yyyy-MM-dd"));
            document.Parameters.AddWithValue("$id", invoice.DocumentId.ToString("D"));
            document.ExecuteNonQuery();

            using var sale = connection.CreateCommand();
            sale.Transaction = transaction;
            sale.CommandText = "UPDATE Sales SET BusinessDate = $date WHERE SaleId = $id;";
            sale.Parameters.AddWithValue("$date", businessDate.ToString("yyyy-MM-dd"));
            sale.Parameters.AddWithValue("$id", invoice.SaleId!.Value.ToString("D"));
            sale.ExecuteNonQuery();

            using var payment = connection.CreateCommand();
            payment.Transaction = transaction;
            payment.CommandText = "UPDATE Payments SET BusinessDate = $date WHERE SaleId = $id;";
            payment.Parameters.AddWithValue("$date", businessDate.ToString("yyyy-MM-dd"));
            payment.Parameters.AddWithValue("$id", invoice.SaleId.Value.ToString("D"));
            payment.ExecuteNonQuery();
            transaction.Commit();
        }

        public string GetReceiptNumber(Guid saleId)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Database.DatabasePath,
                    ForeignKeys = true
                }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT ReceiptNumber FROM Sales WHERE SaleId = $saleId;";
            command.Parameters.AddWithValue("$saleId", saleId.ToString("D"));
            return (string?)command.ExecuteScalar()
                ?? throw new InvalidDataException("Invoice sale did not have a receipt number.");
        }

        public Guid GetDocumentCustomerId(Guid documentId)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Database.DatabasePath,
                    ForeignKeys = true
                }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT CustomerId FROM SalesDocuments WHERE DocumentId = $documentId;";
            command.Parameters.AddWithValue("$documentId", documentId.ToString("D"));
            return Guid.Parse((string?)command.ExecuteScalar()
                ?? throw new InvalidDataException("Invoice was not linked to the customer directory."));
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
