using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class SupplierStore
{
    private readonly SqliteDatabase _database;

    public SupplierStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<SupplierRecord> FindSuppliers(string? query = null, int limit = 500)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Supplier list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT SupplierId, Name, ContactName, Phone, Email, Address, Notes
            FROM Suppliers
            WHERE $query IS NULL
                OR instr(lower(Name), lower($query)) > 0
                OR instr(lower(COALESCE(ContactName, '')), lower($query)) > 0
                OR instr(lower(COALESCE(Phone, '')), lower($query)) > 0
                OR instr(lower(COALESCE(Email, '')), lower($query)) > 0
            ORDER BY Name COLLATE NOCASE
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$query",
            string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim());
        command.Parameters.AddWithValue("$limit", limit);

        var suppliers = new List<SupplierRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            suppliers.Add(ReadSupplier(reader));
        }

        return suppliers;
    }

    public SupplierRecord Save(SaveSupplierRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        EnsureUniqueName(connection, transaction, request.Name, request.SupplierId);

        var supplierId = request.SupplierId ?? Guid.NewGuid();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            if (request.SupplierId is null)
            {
                command.CommandText = """
                    INSERT INTO Suppliers (
                        SupplierId, Name, ContactName, Phone, Email, Address, Notes
                    )
                    VALUES (
                        $supplierId, $name, $contactName, $phone, $email, $address, $notes
                    );
                    """;
            }
            else
            {
                command.CommandText = """
                    UPDATE Suppliers
                    SET Name = $name,
                        ContactName = $contactName,
                        Phone = $phone,
                        Email = $email,
                        Address = $address,
                        Notes = $notes
                    WHERE SupplierId = $supplierId;
                    """;
            }

            AddSupplierParameters(command, supplierId, request);
            if (command.ExecuteNonQuery() != 1)
            {
                throw new KeyNotFoundException("The selected supplier no longer exists.");
            }
        }

        var supplier = FindSupplier(connection, transaction, supplierId)
            ?? throw new InvalidDataException("The saved supplier could not be reloaded.");
        transaction.Commit();
        return supplier;
    }

    private static void ValidateRequest(SaveSupplierRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required to manage suppliers.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        ValidateLength(request.Name, 200, "Supplier names");
        ValidateOptionalLength(request.ContactName, 200, "Contact names");
        ValidateOptionalLength(request.Phone, 50, "Phone numbers");
        ValidateOptionalLength(request.Email, 254, "Email addresses");
        ValidateOptionalLength(request.Address, 500, "Supplier addresses");
        ValidateOptionalLength(request.Notes, 2000, "Supplier notes");
    }

    private static void ValidateLength(string value, int maximum, string label)
    {
        if (value.Trim().Length > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"{label} cannot exceed {maximum} characters.");
        }
    }

    private static void ValidateOptionalLength(string? value, int maximum, string label)
    {
        if (value is not null && value.Trim().Length > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"{label} cannot exceed {maximum} characters.");
        }
    }

    private static void EnsureUniqueName(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        Guid? supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM Suppliers
            WHERE Name = $name COLLATE NOCASE
                AND ($supplierId IS NULL OR SupplierId <> $supplierId)
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue(
            "$supplierId",
            supplierId is Guid id ? id.ToString("D") : DBNull.Value);
        if (command.ExecuteScalar() is not null)
        {
            throw new InvalidOperationException("A supplier with this name already exists.");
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
            throw new UnauthorizedAccessException("An active manager is required to manage suppliers.");
        }
    }

    private static void AddSupplierParameters(
        SqliteCommand command,
        Guid supplierId,
        SaveSupplierRequest request)
    {
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        command.Parameters.AddWithValue("$name", request.Name.Trim());
        command.Parameters.AddWithValue("$contactName", ToDatabaseValue(request.ContactName));
        command.Parameters.AddWithValue("$phone", ToDatabaseValue(request.Phone));
        command.Parameters.AddWithValue("$email", ToDatabaseValue(request.Email));
        command.Parameters.AddWithValue("$address", ToDatabaseValue(request.Address));
        command.Parameters.AddWithValue("$notes", ToDatabaseValue(request.Notes));
    }

    private static SupplierRecord? FindSupplier(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid supplierId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT SupplierId, Name, ContactName, Phone, Email, Address, Notes
            FROM Suppliers
            WHERE SupplierId = $supplierId;
            """;
        command.Parameters.AddWithValue("$supplierId", supplierId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSupplier(reader) : null;
    }

    private static SupplierRecord ReadSupplier(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            ReadNullableString(reader, 2),
            ReadNullableString(reader, 3),
            ReadNullableString(reader, 4),
            ReadNullableString(reader, 5),
            ReadNullableString(reader, 6));

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static object ToDatabaseValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
}
