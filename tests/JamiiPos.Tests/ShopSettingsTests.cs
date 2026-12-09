using JamiiPos.Infrastructure.Checkout;
using JamiiPos.Infrastructure.Database;
using Xunit;

namespace JamiiPos.Tests;

public sealed class ShopSettingsTests
{
    [Fact]
    public void ManagerCanSaveReceiptAndDiscountSettings()
    {
        using var fixture = new SettingsFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");

        fixture.Settings.SaveSettings(
            manager.UserId,
            new ShopSettings(
                "Jamii Booksellers Limited",
                "Machakos Town, Machakos",
                "0712 345 678",
                750));

        var settings = fixture.Settings.GetSettings();
        Assert.Equal("Machakos Town, Machakos", settings.ShopAddress);
        Assert.Equal("0712 345 678", settings.ShopPhone);
        Assert.Equal(750, settings.DiscountManagerThresholdKes);
    }

    [Fact]
    public void CashierCannotSaveSettingsAndNegativeThresholdIsRejected()
    {
        using var fixture = new SettingsFixture();
        var manager = fixture.Store.CreateInitialManager("Manager", "1234");
        var cashier = fixture.Store.CreateUser(
            manager.UserId,
            "Cashier",
            "4321",
            PosUserRole.Cashier);

        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Settings.SaveSettings(
                cashier.UserId,
                new ShopSettings("Shop", "Address", "Phone", 500)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            fixture.Settings.SaveSettings(
                manager.UserId,
                new ShopSettings("Shop", "Address", "Phone", -1)));
    }

    private sealed class SettingsFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosSettingsTests",
            Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase _database;

        public SettingsFixture()
        {
            Directory.CreateDirectory(_directory);
            var databasePath = Path.Combine(_directory, "settings.db");
            _database = new SqliteDatabase(databasePath);
            _database.Initialize();
            Store = new PosStore(_database);
            Settings = new ShopSettingsStore(_database);
        }

        public PosStore Store { get; }
        public ShopSettingsStore Settings { get; }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
