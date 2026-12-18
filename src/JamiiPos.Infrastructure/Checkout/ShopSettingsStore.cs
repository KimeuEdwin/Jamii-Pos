using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed record ShopSettings(
    string ShopName,
    string ShopAddress,
    string ShopPhone,
    long DiscountManagerThresholdKes);

public sealed class ShopSettingsStore : IShopSettingsStore
{
    private readonly SqliteDatabase _database;

    public ShopSettingsStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public ShopSettings GetSettings()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Key, Value
            FROM AppSettings
            WHERE Key IN (
                'shop_name',
                'shop_address',
                'shop_phone',
                'discount_manager_threshold_kes'
            );
            """;
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            settings[reader.GetString(0)] = reader.GetString(1);
        }

        if (!long.TryParse(
                settings.GetValueOrDefault("discount_manager_threshold_kes"),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var threshold)
            || threshold < 0)
        {
            throw new InvalidDataException("The discount manager threshold setting is invalid.");
        }

        return new ShopSettings(
            settings.GetValueOrDefault("shop_name", "Jamii Booksellers Limited"),
            settings.GetValueOrDefault("shop_address", "Machakos, Kenya"),
            settings.GetValueOrDefault("shop_phone", string.Empty),
            threshold);
    }

    public void SaveSettings(Guid managerUserId, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(managerUserId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ShopName);
        if (settings.ShopName.Trim().Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Shop name cannot exceed 200 characters.");
        }

        if (settings.ShopAddress.Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Shop address cannot exceed 300 characters.");
        }

        if (settings.ShopPhone.Length > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Shop phone cannot exceed 50 characters.");
        }

        if (settings.DiscountManagerThresholdKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Manager discount threshold cannot be negative.");
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        using (var manager = connection.CreateCommand())
        {
            manager.Transaction = transaction;
            manager.CommandText = """
                SELECT 1 FROM Users
                WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
                """;
            manager.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            if (manager.ExecuteScalar() is null)
            {
                throw new UnauthorizedAccessException("An active manager is required.");
            }
        }

        SaveSetting(connection, transaction, "shop_name", settings.ShopName.Trim());
        SaveSetting(connection, transaction, "shop_address", settings.ShopAddress.Trim());
        SaveSetting(connection, transaction, "shop_phone", settings.ShopPhone.Trim());
        SaveSetting(
            connection,
            transaction,
            "discount_manager_threshold_kes",
            settings.DiscountManagerThresholdKes.ToString(CultureInfo.InvariantCulture));
        transaction.Commit();
    }

    private static void SaveSetting(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string key,
        string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AppSettings (Key, Value)
            VALUES ($key, $value)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }
}
