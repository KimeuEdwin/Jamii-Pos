using System.Windows;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;

namespace JamiiPos.App;

public partial class App : Application
{
    public static SqliteDatabase Database { get; private set; } = null!;
    public static PosStore Store { get; private set; } = null!;
    public static ProductCatalogStore ProductCatalog { get; private set; } = null!;
    public static StockReceivingStore StockReceiving { get; private set; } = null!;
    public static StockAdjustmentStore StockAdjustment { get; private set; } = null!;
    public static DailyReportStore DailyReport { get; private set; } = null!;
    public static ProductImportStore ProductImport { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Database = SqliteDatabase.CreateDefault();
        Database.Initialize();
        Store = new PosStore(Database);
        ProductCatalog = new ProductCatalogStore(Database);
        StockReceiving = new StockReceivingStore(Database);
        StockAdjustment = new StockAdjustmentStore(Database);
        DailyReport = new DailyReportStore(Database);
        ProductImport = new ProductImportStore(Database);
        base.OnStartup(e);
    }
}
