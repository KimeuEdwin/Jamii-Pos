using System.Windows;
using System.IO;
using JamiiPos.Infrastructure.Backup;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class App : Application
{
    public static SqliteDatabase Database { get; private set; } = null!;
    public static PosStore Store { get; private set; } = null!;
    public static ProductCatalogStore ProductCatalog { get; private set; } = null!;
    public static StockReceivingStore StockReceiving { get; private set; } = null!;
    public static WarehouseInventoryStore WarehouseInventory { get; private set; } = null!;
    public static StockAdjustmentStore StockAdjustment { get; private set; } = null!;
    public static DailyReportStore DailyReport { get; private set; } = null!;
    public static ProductImportStore ProductImport { get; private set; } = null!;
    public static BackupStore Backup { get; private set; } = null!;
    public static ShopSettingsStore ShopSettings { get; private set; } = null!;
    public static SaleCorrectionStore SaleCorrection { get; private set; } = null!;
    public static SalesDocumentStore SalesDocuments { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Database = SqliteDatabase.CreateDefault();
        Database.Initialize();
        Store = new PosStore(Database);
        ProductCatalog = new ProductCatalogStore(Database);
        StockReceiving = new StockReceivingStore(Database);
        WarehouseInventory = new WarehouseInventoryStore(Database);
        StockAdjustment = new StockAdjustmentStore(Database);
        DailyReport = new DailyReportStore(Database);
        ProductImport = new ProductImportStore(Database);
        Backup = new BackupStore(Database);
        ShopSettings = new ShopSettingsStore(Database);
        SaleCorrection = new SaleCorrectionStore(Database);
        SalesDocuments = new SalesDocumentStore(Database);
        try
        {
            Backup.RunDailyAutomaticBackup();
        }
        catch (IOException)
        {
            // The till remains usable; Windows will retry on a later launch.
        }
        catch (UnauthorizedAccessException)
        {
            // The till remains usable; Windows will retry on a later launch.
        }
        catch (SqliteException)
        {
            // The till remains usable; Windows will retry on a later launch.
        }
        base.OnStartup(e);
    }
}
