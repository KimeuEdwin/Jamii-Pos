using System.Globalization;
using JamiiPos.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Infrastructure.Checkout;

public sealed class CashBankingStore
{
    private readonly SqliteDatabase _database;

    public CashBankingStore(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public IReadOnlyList<BankAccountRecord> FindAccounts(bool includeInactive = false)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT BankAccountId, AccountName, IsActive
            FROM BankAccounts
            WHERE $includeInactive = 1 OR IsActive = 1
            ORDER BY IsActive DESC, AccountName COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$includeInactive", includeInactive ? 1 : 0);

        var accounts = new List<BankAccountRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            accounts.Add(new BankAccountRecord(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetInt32(2) == 1));
        }

        return accounts;
    }

    public BankAccountRecord CreateAccount(Guid managerUserId, string accountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        if (managerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(managerUserId));
        }

        var normalizedName = accountName.Trim();
        if (normalizedName.Length > 120)
        {
            throw new ArgumentOutOfRangeException(nameof(accountName), "Bank or account name cannot exceed 120 characters.");
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM BankAccounts WHERE AccountName = $name COLLATE NOCASE;";
            exists.Parameters.AddWithValue("$name", normalizedName);
            if (exists.ExecuteScalar() is not null)
            {
                throw new InvalidOperationException("A bank or account with that name already exists.");
            }
        }

        var account = new BankAccountRecord(Guid.NewGuid(), normalizedName, true);
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO BankAccounts (
                    BankAccountId, AccountName, IsActive, CreatedUtc, CreatedByUserId
                )
                VALUES ($id, $name, 1, $createdUtc, $userId);
                """;
            insert.Parameters.AddWithValue("$id", account.BankAccountId.ToString("D"));
            insert.Parameters.AddWithValue("$name", account.AccountName);
            insert.Parameters.AddWithValue("$createdUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        return account;
    }

    public void SetAccountActive(Guid managerUserId, Guid bankAccountId, bool isActive)
    {
        if (managerUserId == Guid.Empty || bankAccountId == Guid.Empty)
        {
            throw new ArgumentException("A manager and bank account are required.");
        }

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, managerUserId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE BankAccounts
            SET IsActive = $isActive
            WHERE BankAccountId = $accountId;
            """;
        command.Parameters.AddWithValue("$isActive", isActive ? 1 : 0);
        command.Parameters.AddWithValue("$accountId", bankAccountId.ToString("D"));
        if (command.ExecuteNonQuery() != 1)
        {
            throw new KeyNotFoundException("The selected bank account no longer exists.");
        }

        transaction.Commit();
    }

    public IReadOnlyList<CashBankingSnapshot> Find(DateOnly bankingDate, int limit = 500)
    {
        if (bankingDate == default)
        {
            throw new ArgumentOutOfRangeException(nameof(bankingDate), "Choose a banking date.");
        }

        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Banking list size must be between 1 and 1000.");
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.BankingId, b.BankingNumber, b.BankingDate, b.EnteredUtc,
                b.BankAccountLabel, b.AmountKes, b.DepositReference, b.Notes,
                u.DisplayName
            FROM CashBankings b
            JOIN Users u ON u.UserId = b.RecordedByUserId
            WHERE b.BankingDate = $bankingDate
            ORDER BY b.EnteredUtc DESC, b.BankingNumber DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue(
            "$bankingDate",
            bankingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$limit", limit);

        var bankings = new List<CashBankingSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            bankings.Add(new CashBankingSnapshot(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(4),
                reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8)));
        }

        return bankings;
    }

    public CashBankingSnapshot Record(CreateCashBankingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();
        EnsureManager(connection, transaction, request.ManagerUserId);
        var account = request.BankAccountId is Guid bankAccountId
            ? ReadActiveAccount(connection, transaction, bankAccountId)
            : FindOrCreateAccount(
                connection,
                transaction,
                request.ManagerUserId,
                request.BankAccountLabel);

        var now = DateTimeOffset.UtcNow;
        var businessDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var bankingId = Guid.NewGuid();
        var bankingNumber = NextBankingNumber(
            connection,
            transaction,
            request.BankingDate.Year.ToString(CultureInfo.InvariantCulture));
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO CashBankings (
                    BankingId, BankingNumber, BankingDate, EnteredUtc, BusinessDate,
                    BankAccountLabel, AmountKes, DepositReference, Notes, RecordedByUserId,
                    BankAccountId
                )
                VALUES (
                    $bankingId, $bankingNumber, $bankingDate, $enteredUtc, $businessDate,
                    $bankAccountLabel, $amount, $depositReference, $notes, $userId,
                    $bankAccountId
                );
                """;
            command.Parameters.AddWithValue("$bankingId", bankingId.ToString("D"));
            command.Parameters.AddWithValue("$bankingNumber", bankingNumber);
            command.Parameters.AddWithValue(
                "$bankingDate",
                request.BankingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$enteredUtc", now.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$businessDate", businessDate);
            command.Parameters.AddWithValue("$bankAccountLabel", account.AccountName);
            command.Parameters.AddWithValue("$amount", request.AmountKes);
            command.Parameters.AddWithValue("$depositReference", DbValue(request.DepositReference));
            command.Parameters.AddWithValue("$notes", DbValue(request.Notes));
            command.Parameters.AddWithValue("$userId", request.ManagerUserId.ToString("D"));
            command.Parameters.AddWithValue("$bankAccountId", account.BankAccountId.ToString("D"));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return Find(request.BankingDate)
                .FirstOrDefault(banking => banking.BankingId == bankingId)
            ?? throw new InvalidDataException("The saved banking record could not be reloaded.");
    }

    private static void ValidateRequest(CreateCashBankingRequest request)
    {
        if (request.ManagerUserId == Guid.Empty)
        {
            throw new ArgumentException("A manager account is required.", nameof(request));
        }

        if (request.BankingDate == default
            || request.BankingDate > DateOnly.FromDateTime(DateTime.Today))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Banking date must be today or earlier.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.BankAccountLabel);
        if (request.BankAccountLabel.Trim().Length > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Bank or account label cannot exceed 120 characters.");
        }

        if (request.AmountKes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Banking amount must be greater than zero.");
        }

        if (request.DepositReference?.Trim().Length > 100 || request.Notes?.Trim().Length > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Banking reference or notes are too long.");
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
            throw new UnauthorizedAccessException("An active manager must record bankings.");
        }
    }

    private static BankAccountRecord FindOrCreateAccount(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid managerUserId,
        string accountName)
    {
        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT BankAccountId, AccountName, IsActive
                FROM BankAccounts
                WHERE AccountName = $name COLLATE NOCASE;
                """;
            find.Parameters.AddWithValue("$name", accountName.Trim());
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                if (reader.GetInt32(2) != 1)
                {
                    throw new InvalidOperationException("This bank account is inactive. Select an active account.");
                }

                return new BankAccountRecord(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    true);
            }
        }

        var accountId = Guid.NewGuid();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO BankAccounts (
                    BankAccountId, AccountName, IsActive, CreatedUtc, CreatedByUserId
                )
                VALUES ($id, $name, 1, $createdUtc, $userId);
                """;
            insert.Parameters.AddWithValue("$id", accountId.ToString("D"));
            insert.Parameters.AddWithValue("$name", accountName.Trim());
            insert.Parameters.AddWithValue("$createdUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$userId", managerUserId.ToString("D"));
            insert.ExecuteNonQuery();
        }

        return new BankAccountRecord(accountId, accountName.Trim(), true);
    }

    private static BankAccountRecord ReadActiveAccount(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid bankAccountId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT AccountName
            FROM BankAccounts
            WHERE BankAccountId = $accountId AND IsActive = 1;
            """;
        command.Parameters.AddWithValue("$accountId", bankAccountId.ToString("D"));
        var name = command.ExecuteScalar() as string;
        return name is null
            ? throw new InvalidOperationException("Select an active bank or account.")
            : new BankAccountRecord(bankAccountId, name, true);
    }

    private static string NextBankingNumber(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string businessYear)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO CashBankingSequences (BusinessYear, LastSequence)
            VALUES ($year, 1)
            ON CONFLICT (BusinessYear)
            DO UPDATE SET LastSequence = LastSequence + 1
            RETURNING LastSequence;
            """;
        command.Parameters.AddWithValue("$year", businessYear);
        var sequence = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return $"BK-{businessYear}-{sequence:000000}";
    }

    private static object DbValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
}
