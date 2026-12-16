# Jamii Booksellers POS

An offline-first Windows till for Jamii Booksellers Limited. The app is being built in small, reviewable steps.

## Current capabilities

The first checkout flow now includes:

- First-run setup for a manager PIN, plus PIN login and manager-created cashier/manager accounts.
- A manager-only product catalogue to search, add, and edit products and supplier names. Product IDs stay stable, and existing stock cannot be edited from this screen.
- A manager-only supplier stock receipt screen. It records supplier, optional invoice/delivery reference, quantity and unit cost; stock and the receipt history entry save together, and the product's current buying price updates to the received unit cost.
- A manager-only stock-control screen showing products at or below reorder level, plus adjustments for damaged/lost goods, stock-count corrections, and other reasoned changes.
- A manager-only daily report and end-of-day cash close showing gross/net sales, sale count, category totals, top-selling items, opening float, expected cash, counted cash and the difference.
- A manager-only CSV/Excel product importer with preview, row validation, stable-ID/barcode matching, and all-or-nothing database saving.
- Automatic daily SQLite backup to a manager-chosen folder, plus manual backup and validated restore with a safety copy.
- A manager-only shop settings screen for the shop name, address, phone and manager-discount threshold.
- A documents screen for independently issued quotations, proforma invoices and final invoices, with required customer name and phone, item/price snapshots, printing and reprinting.
- Final invoices post sales and reduce tracked stock when issued. Cash, M-Pesa or other payments can be recorded in full or in parts; only cash received is counted in the drawer on the payment date.
- Quick-sale buttons for frequently selected products and manager-only full-sale void/return actions that create reversal records, refund cash, and restock tracked products.
- Product search by name or barcode/ISBN; scanning a matching barcode adds it to the cart.
- Cart quantity controls, line and sale discounts, and manager PIN approval when the discount exceeds the configured threshold.
- Cash tender/change calculation and transactional saving of the sale, payment, and tracked-stock deductions.
- A saved receipt with shop details, timestamp, receipt number, items, discounts, totals, cashier, payment and change; print after sale or reprint by receipt number.
- A 30-product sample catalogue, a local SQLite database, and calculation/checkout tests.

Receipt and document printing use the Windows printer driver and its print dialog. Install the printer driver and choose the correct paper size in Windows first. Physical printing has not been tested in this Mac environment. Final invoices are commercial invoices, not KRA/eTIMS tax invoices. Voiding or returning a final invoice creates an audited correction, restocks items and reverses recorded payments using their original methods. Use sample data for testing only; this build is not ready for live sales.

## Requirements

- Windows 10 or 11.
- .NET 10 SDK.

## Run and test

On Windows 10 or 11, open PowerShell in this folder and run:

```text
dotnet test JamiiPos.sln
dotnet run --project src/JamiiPos.App/JamiiPos.App.csproj
```

On first launch the app creates the local database under `%LOCALAPPDATA%\JamiiBooksellers\JamiiPos.db`, applies any pending migrations, and loads the sample catalogue if it is empty. The sample catalogue is for testing only; replace it with the shop's real product list before live sales.

## Try a sample checkout on Windows

1. Launch the app. On first run, create the manager account with a test PIN.
2. Select **Add user** to create a cashier account, then log out and sign in as that cashier.
3. Search for `JB-STAT-001` or scan/type that barcode and press Enter, then press the cart's **+** button once to make the quantity two.
4. Enter `200` as cash received. The total should be KES 100 and change KES 100. Complete the sale and choose **Yes** to print it, or **No** to skip printing.
5. Search for the barcode again; stock should now be 78, down from the sample opening quantity of 80.
6. To test manager approval, add a product worth more than KES 500, enter a discount over KES 500, and complete the sale with a manager PIN.
7. Use **Reprint receipt** in the top bar and enter the receipt number shown after the sale.
8. While signed in as manager, choose **Products** to search the catalogue, add a product, or select a product and choose **Edit selected**. On a new product you may set opening stock; on an existing product, stock is read-only so its history stays consistent.
9. Choose **Receive stock**, select a tracked product, enter supplier, delivery reference, received quantity and unit buying cost, then save. Confirm the quantity and current buying price change and that the receipt appears in stock history (the full history screen is a later step).
10. Choose **Stock control** → **Adjust stock**. Select a product, choose **Damaged** or **Lost**, enter a negative quantity and a note, then save. Confirm stock decreases.
11. Try **Stock count correction** with a negative or positive difference. On the **Low stock** tab, products at or below their reorder level should appear; services should not.
12. Choose **Daily report**. Select today, enter the starting drawer float, confirm net sales and sale count, and compare counted cash with the expected amount. Record the close once; the date cannot be closed again with the same app.
13. Choose **Import**. Download the CSV template or prepare an Excel .xlsx/CSV file with Name, Category, Barcode, PurchasePriceKes, SellingPriceKes, StockQuantity, ReorderLevel, TracksStock, SupplierName and ProductId columns. Review valid/invalid rows, then confirm the import. Existing barcodes are updated; new rows receive stable IDs.
14. Choose **Backup**. Save a backup folder, create a manual backup, or choose a `.db` backup to restore. Restore requires manager approval and a restart.
15. Choose **Settings**. Enter the exact shop name, Machakos address and phone number, and confirm the discount threshold that requires manager approval.
16. Add a product using a quick button or use the list, complete a test sale, then choose **Void / return**. Enter the receipt number and required reason. Confirm the correction receipt, cash refund and stock return, and verify the original sale cannot be corrected twice.
17. Choose **Quotations & invoices**. Create a quotation and a proforma invoice for a customer; confirm they print and do not change stock or the daily sales report. Create a final invoice and verify stock decreases immediately. Record a partial cash payment and a separate M-Pesa/other payment; check the remaining balance and confirm only cash received affects the drawer. Use **Void / return** with the invoice number and a reason; confirm the invoice is marked corrected, stock is restored and recorded payments are reversed using their original methods.

The starter data and test PINs are not real shop data. Do not use the sample catalogue for live trading.

## Database notes

- All prices and amounts are stored as whole Kenyan shillings in integer columns.
- Product and sale records use stable IDs; receipt lines retain product-name and price snapshots.
- Sale, stock, and payment history tables are designed to retain reversal records rather than deleting sales.
- Quotations and proforma invoices are stored separately and do not post sales. Final invoices link to the normal sales and stock history; invoice payment dates and users are retained for audit and cash-close calculations.
- Supplier receipts retain their supplier, invoice/delivery reference and unit cost on the stock movement; a later product price change does not overwrite that receipt history.
- Database migrations are embedded in `src/JamiiPos.Infrastructure/Database/Migrations` and recorded in `SchemaMigrations`.
