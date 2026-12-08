using System.Windows;
using JamiiPos.Infrastructure.Database;

namespace JamiiPos.App;

public partial class App : Application
{
    public static SqliteDatabase Database { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Database = SqliteDatabase.CreateDefault();
        Database.Initialize();
        base.OnStartup(e);
    }
}
