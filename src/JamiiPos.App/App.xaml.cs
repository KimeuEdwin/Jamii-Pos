using System.Windows;
using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;

namespace JamiiPos.App;

public partial class App : Application
{
    public static SqliteDatabase Database { get; private set; } = null!;
    public static PosStore Store { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Database = SqliteDatabase.CreateDefault();
        Database.Initialize();
        Store = new PosStore(Database);
        base.OnStartup(e);
    }
}
