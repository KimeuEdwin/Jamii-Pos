using System.IO;
using System.Windows;
using JamiiPos.Infrastructure.Backup;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using System.Text.Json;

namespace JamiiPos.App;

public partial class App : Application
{
    private static readonly string ClientSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JamiiBooksellers",
        "client.json");

    public static SqliteDatabase Database { get; private set; } = null!;
    public static IPosStore Store { get; private set; } = null!;
    public static IProductCatalogStore ProductCatalog { get; private set; } = null!;
    public static StockReceivingStore StockReceiving { get; private set; } = null!;
    public static WarehouseInventoryStore WarehouseInventory { get; private set; } = null!;
    public static StockAdjustmentStore StockAdjustment { get; private set; } = null!;
    public static DailyReportStore DailyReport { get; private set; } = null!;
    public static CashBankingStore CashBankings { get; private set; } = null!;
    public static CustomerDirectoryStore Customers { get; private set; } = null!;
    public static FinancialStatementStore FinancialStatements { get; private set; } = null!;
    public static ProductImportStore ProductImport { get; private set; } = null!;
    public static BackupStore Backup { get; private set; } = null!;
    public static SupplierStore Suppliers { get; private set; } = null!;
    public static SupplierPurchasingStore SupplierPurchasing { get; private set; } = null!;
    public static SupplierAccountingStore SupplierAccounting { get; private set; } = null!;
    public static IShopSettingsStore ShopSettings { get; private set; } = null!;
    public static SaleCorrectionStore SaleCorrection { get; private set; } = null!;
    public static ISalesDocumentStore SalesDocuments { get; private set; } = null!;
    public static CustomerInvoiceNoteStore CustomerInvoiceNotes { get; private set; } = null!;
    public static CentralPosClient? RemoteClient { get; private set; }
    public static bool IsCentralClient { get; private set; }

    public static IReadOnlyList<CustomerRecord> FindCustomers(string? query = null) =>
        IsCentralClient
            ? RemoteClient?.FindCustomers(query)
                ?? throw new InvalidOperationException("The central POS server is not connected.")
            : Customers.Find(query);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        IsCentralClient = !e.Args.Contains("--server-local", StringComparer.OrdinalIgnoreCase);
        if (IsCentralClient)
        {
            if (!StartCentralClient())
            {
                Shutdown();
                return;
            }
        }
        else
        {
            StartServerLocalApp();
        }

        if (MainWindow is null)
        {
            MainWindow = new MainWindow();
        }

        MainWindow.Show();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RemoteClient?.Dispose();
        base.OnExit(e);
    }

    private bool StartCentralClient()
    {
        var initialAddress = LoadServerAddress();
        var connectionWindow = new ServerConnectionWindow(initialAddress);
        if (connectionWindow.ShowDialog() != true || connectionWindow.ConnectedClient is null)
        {
            return false;
        }

        RemoteClient = connectionWindow.ConnectedClient;
        SaveServerAddress(RemoteClient.BaseAddress);
        Store = RemoteClient;
        ProductCatalog = RemoteClient;
        SalesDocuments = RemoteClient;
        ShopSettings = RemoteClient;
        return true;
    }

    private static void StartServerLocalApp()
    {
        Database = SqliteDatabase.CreateDefault();
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var seedSampleProducts = string.IsNullOrWhiteSpace(environment)
            || string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase);
        Database.Initialize(seedSampleProducts);
        var store = new PosStore(Database);
        Store = store;
        ProductCatalog = new ProductCatalogStore(Database);
        StockReceiving = new StockReceivingStore(Database);
        WarehouseInventory = new WarehouseInventoryStore(Database);
        StockAdjustment = new StockAdjustmentStore(Database);
        DailyReport = new DailyReportStore(Database);
        CashBankings = new CashBankingStore(Database);
        Customers = new CustomerDirectoryStore(Database);
        FinancialStatements = new FinancialStatementStore(Database);
        ProductImport = new ProductImportStore(Database);
        Backup = new BackupStore(Database);
        Suppliers = new SupplierStore(Database);
        SupplierPurchasing = new SupplierPurchasingStore(Database);
        SupplierAccounting = new SupplierAccountingStore(Database);
        ShopSettings = new ShopSettingsStore(Database);
        SaleCorrection = new SaleCorrectionStore(Database);
        SalesDocuments = new SalesDocumentStore(Database);
        CustomerInvoiceNotes = new CustomerInvoiceNoteStore(Database);
    }

    private static string LoadServerAddress()
    {
        if (!File.Exists(ClientSettingsPath))
        {
            return "https://akili-pos-server:5443";
        }

        try
        {
            var settings = JsonSerializer.Deserialize<ClientSettings>(
                File.ReadAllText(ClientSettingsPath));
            return string.IsNullOrWhiteSpace(settings?.ServerAddress)
                ? "https://akili-pos-server:5443"
                : settings.ServerAddress;
        }
        catch (JsonException)
        {
            return "https://akili-pos-server:5443";
        }
        catch (IOException)
        {
            return "https://akili-pos-server:5443";
        }
    }

    private static void SaveServerAddress(Uri serverAddress)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ClientSettingsPath)!);
        File.WriteAllText(
            ClientSettingsPath,
            JsonSerializer.Serialize(new ClientSettings(serverAddress.AbsoluteUri)));
    }

    private sealed record ClientSettings(string ServerAddress);
}
