using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class CustomerDirectoryStore
{
    private readonly SqliteDatabase _database;

    public CustomerDirectoryStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<CustomerRecord> Find(string? query = null, int limit = 1000)
    {
        if (limit is < 1 or > 2000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Customer list size must be between 1 and 2000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CustomerId, Name, Phone, Address, IsActive
            FROM Customers
            WHERE IsActive = 1
                AND ($query IS NULL
                    OR instr(lower(Name), lower($query)) > 0
                    OR instr(lower(Phone), lower($query)) > 0)
            ORDER BY Name COLLATE NOCASE, Phone COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var customers = new List<CustomerRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            customers.Add(ReadCustomer(reader));
        }

        return customers;
    }

    public CustomerRecord Save(
        Guid managerUserId,
        Guid? customerId,
        string name,
        string phone,
        string? address)
    {
        ValidateDetails(name, phone, address);
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(managerUserId));
        }

        var normalizedName = name.Trim();
        var normalizedPhone = phone.Trim();
        var normalizedAddress = Normalize(address);
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        EnsureNoDuplicate(connection, transaction, normalizedName, normalizedPhone, customerId);

        var id = customerId ?? Guid.NewGuid();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (customerId is not null)
        {
            command.CommandText = """
                UPDATE Customers
                SET Name = $name, Phone = $phone, Address = $address, IsActive = 1
                WHERE CustomerId = $customerId;
                """;
        }
        else
        {
            command.CommandText = """
                INSERT INTO Customers (
                    CustomerId, Name, Phone, Address, IsActive, CreatedUtc, CreatedByUserId
                )
                VALUES ($customerId, $name, $phone, $address, 1, $createdUtc, $userId);
                """;
            command.Parameters.AddWithValue("$createdUtc", DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
        }

        command.Parameters.AddWithValue("$customerId", id.ToString("D"));
        command.Parameters.AddWithValue("$name", normalizedName);
        command.Parameters.AddWithValue("$phone", normalizedPhone);
        command.Parameters.AddWithValue("$address", DbValue(normalizedAddress));
        if (command.ExecuteNonQuery() != 1)
        {
            throw new KeyNotFoundException("The selected customer no longer exists.");
        }

        transaction.Commit();
        return new CustomerRecord(id, normalizedName, normalizedPhone, normalizedAddress, true);
    }

    public void SetActive(Guid managerUserId, Guid customerId, bool isActive)
    {
        if (managerUserId == Guid.Empty || customerId == Guid.Empty)
        {
            throw new ArgumentException("A manager and customer are required.");
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE Customers SET IsActive = $active WHERE CustomerId = $customerId;";
        command.Parameters.AddWithValue("$active", isActive ? 1 : 0);
        command.Parameters.AddWithValue("$customerId", customerId.ToString("D"));
        if (command.ExecuteNonQuery() != 1)
        {
            throw new KeyNotFoundException("The selected customer no longer exists.");
        }

        transaction.Commit();
    }

    internal static Guid EnsureForInvoice(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid? requestedCustomerId,
        string name,
        string phone,
        string? address,
        Guid createdByUserId,
        DateTimeOffset createdUtc)
    {
        var normalizedName = name.Trim();
        var normalizedPhone = phone.Trim();
        if (requestedCustomerId is Guid customerId)
        {
            using var selected = connection.CreateCommand();
            selected.Transaction = transaction;
            selected.CommandText = """
                SELECT Name, Phone
                FROM Customers
                WHERE CustomerId = $customerId AND IsActive = 1;
                """;
            selected.Parameters.AddWithValue("$customerId", customerId.ToString("D"));
            using var reader = selected.ExecuteReader();
            if (!reader.Read()
                || !string.Equals(reader.GetString(0), normalizedName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(reader.GetString(1), normalizedPhone, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "The selected customer does not match the entered name and phone.",
                    nameof(requestedCustomerId));
            }

            return customerId;
        }

        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT CustomerId
                FROM Customers
                WHERE Name = $name COLLATE NOCASE
                    AND Phone = $phone COLLATE NOCASE;
                """;
            find.Parameters.AddWithValue("$name", normalizedName);
            find.Parameters.AddWithValue("$phone", normalizedPhone);
            if (find.ExecuteScalar() is string existingId)
            {
                return Guid.Parse(existingId);
            }
        }

        var newId = Guid.NewGuid();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO Customers (
                    CustomerId, Name, Phone, Address, IsActive, CreatedUtc, CreatedByUserId
                )
                VALUES ($customerId, $name, $phone, $address, 1, $createdUtc, $userId);
                """;
            insert.Parameters.AddWithValue("$customerId", newId.ToString("D"));
            insert.Parameters.AddWithValue("$name", normalizedName);
            insert.Parameters.AddWithValue("$phone", normalizedPhone);
            insert.Parameters.AddWithValue("$address", DbValue(Normalize(address)));
            insert.Parameters.AddWithValue("$createdUtc", createdUtc.ToString("O"));
            insert.Parameters.AddWithValue("$userId", createdByUserId.ToString("D"));
            insert.ExecuteNonQuery();
        }

        return newId;
    }

    private static CustomerRecord ReadCustomer(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4) == 1);

    private static void ValidateDetails(string name, string phone, string? address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        if (name.Trim().Length > 120 || phone.Trim().Length > 40 || address?.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(name), "Customer details are too long.");
        }
    }

    private static void EnsureNoDuplicate(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        string phone,
        Guid? exceptCustomerId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM Customers
            WHERE Name = $name COLLATE NOCASE
                AND Phone = $phone COLLATE NOCASE
                AND ($exceptId IS NULL OR CustomerId != $exceptId);
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue(
            "$phone",
            phone);
        command.Parameters.AddWithValue(
            "$exceptId",
            exceptCustomerId is Guid id ? id.ToString("D") : DBNull.Value);
        if (command.ExecuteScalar() is not null)
        {
            throw new InvalidOperationException("A customer with that name and phone already exists.");
        }
    }

    private static void EnsureManager(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid managerUserId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM Users
            WHERE UserId = $userId AND Role = 'manager' AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
        if (command.ExecuteScalar() is null)
        {
            throw new UnauthorizedAccessException("An active manager is required to manage customers.");
        }
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object DbValue(string? value) => value is null ? DBNull.Value : value;
}
