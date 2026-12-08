# Jamii Booksellers POS

An offline-first Windows till for Jamii Booksellers Limited. The app is being built in small, reviewable steps.

## Current step

The foundation includes:

- A Windows WPF application shell.
- A local SQLite database with a versioned initial migration.
- A starter catalogue of 30 example products and opening stock movements.
- Integer-KES sale, stock, and cash-drawer calculation rules with automated tests.

The sales screen, logins, receipt printing, stock workflows, reports, importing, backups, and restore are not implemented yet.

## Requirements

- Windows 10 or 11.
- .NET 10 SDK.

## Run and test

From this folder in PowerShell or Command Prompt:

```text
dotnet test JamiiPos.sln
dotnet run --project src/JamiiPos.App/JamiiPos.App.csproj
```

On first launch the app creates the local database under `%LOCALAPPDATA%\JamiiBooksellers\JamiiPos.db`, applies any pending migrations, and loads the sample catalogue if it is empty. The sample catalogue is for testing only; replace it with the shop's real product list before live sales.

## Database notes

- All prices and amounts are stored as whole Kenyan shillings in integer columns.
- Product and sale records use stable IDs; receipt lines retain product-name and price snapshots.
- Sale, stock, and payment history tables are designed to retain reversal records rather than deleting sales.
- Database migrations are embedded in `src/JamiiPos.Infrastructure/Database/Migrations` and recorded in `SchemaMigrations`.
