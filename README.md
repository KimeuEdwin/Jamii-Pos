# AKILI v.1.0

AKILI v.1.0 is the Windows point-of-sale system for Jamii Booksellers Limited.
Cashier terminals connect to a central POS service on the shop network; the
SQLite database stays on the server computer.

## Current capabilities

The first checkout flow now includes:

- First-run setup for a manager PIN, plus PIN login and manager-created cashier/manager accounts.
- A manager-only product catalogue to search, add, and edit products and supplier names. Product IDs stay stable, and existing stock cannot be edited from this screen.
- A manager-only supplier stock receipt screen. It records supplier, optional invoice/delivery reference, quantity and unit cost; stock and the receipt history entry save together, and the product's current buying price updates to the received unit cost.
- A manager-only supplier directory for supplier names, contacts, phone, email, address and notes. Supplier records are kept for the purchase and stock history.
- Printable supplier purchase orders with draft editing, order statuses, expected delivery dates and totals. Deliveries can be received in parts; only quantities actually received enter Warehouse stock, with each receipt linked to the order and delivery reference.
- Printable supplier Goods Return Notes with product quantities, return reason, supplier reference and estimated value. Posting a note after the goods leave deducts Warehouse stock once and records the manager; any supplier credit or debit is entered separately in Supplier accounts.
- A manager-only stock-control screen showing products at or below reorder level, plus adjustments for damaged/lost goods, stock-count corrections, and other reasoned changes.
- A manager-only daily report and end-of-day cash close showing gross/net sales, sale count, category totals, top-selling items, opening float, expected cash, counted cash and the difference.
- A manager-only banking register with a reusable bank/account list. Managers can add or deactivate accounts, then select an account while recording a deposit. Banking records remain reference-only and do not change expected till cash or track bank balances.
- Manager-only customer, supplier and product statements with date ranges, opening/running/closing balances and printing. Customer statements include invoices, payments, credit/debit notes, voids, returns and refunds; supplier statements include bills, payments and notes; product statements show Main Store and Warehouse movements separately, including transfers.
- A customer directory linked to invoices. Existing invoice customers are backfilled using their saved name and phone; new invoice customers are added automatically and cashiers can select a saved customer on a terminal.
- A manager-only CSV/Excel product importer with preview, row validation, stable-ID/barcode matching, and all-or-nothing database saving.
- Automatic daily SQLite backup by the running central server service when a manager-chosen folder is configured, plus manual backup and validated restore with a safety copy.
- A manager-only shop settings screen for the shop name, address, phone and manager-discount threshold.
- A documents screen for independently issued quotations, proforma invoices and final invoices, with required customer name and phone, item/price snapshots, printing and reprinting.
- Final invoices post sales and reduce tracked stock when issued. Cash, M-Pesa or other payments can be recorded in full or in parts; only cash received is counted in the drawer on the payment date.
- Manager-only customer credit and debit notes linked to a single final invoice. Credits reduce the amount due and record any refund above the remaining balance; returned tracked items are restocked to Main Store once. Notes can be printed and reprinted, and remain in the audit history.
- Manager-only supplier accounts with bills, payments, and supplier credit/debit notes. Bills do not change stock; purchase-order receipts remain the only receiving action. Supplier balances are calculated from account entries, and cash payments reduce expected drawer cash.
- Quick-sale buttons for frequently selected products and manager-only full-sale void/return actions that create reversal records, refund cash, and restock tracked products.
- Product search by name or barcode/ISBN; scanning a matching barcode adds it to the cart.
- Cart quantity controls, line and sale discounts, and manager PIN approval when the discount exceeds the configured threshold.
- Cash tender/change calculation and transactional saving of the sale, payment, and tracked-stock deductions.
- A saved receipt with shop details, timestamp, receipt number, items, discounts, totals, cashier, payment and change; print after sale or reprint by receipt number.
- A 30-product sample catalogue, a central SQLite database, and calculation/checkout tests.

Receipt and document printing use the Windows printer driver and its print dialog. Install the printer driver and choose the correct paper size in Windows first. Physical printing has not been tested in this Mac environment. Final invoices are commercial invoices, not KRA/eTIMS tax invoices. Voiding or returning a final invoice creates an audited correction, restocks items and reverses recorded payments using their original methods. Use sample data for testing only; this build is not ready for live sales.

## Requirements

- Windows 10 or 11.
- .NET 10 SDK.

## Run and test

On Windows 10 or 11, open PowerShell in this folder and run the tests:

```text
dotnet test JamiiPos.sln
```

The default WPF app mode is a cashier terminal: it asks for the central server address and does not create or open a local database. The server computer runs the ASP.NET Core POS service and stores the database on its local disk. For a one-computer development setup, create the initial manager in server-local mode, run the API with `dotnet run --project src/JamiiPos.Server/JamiiPos.Server.csproj`, then connect the cashier app to `http://localhost:5080`. HTTP is allowed only for loopback development.

Manager and administration work runs in the WPF app on the server computer:

```text
dotnet run --project src/JamiiPos.App/JamiiPos.App.csproj -- --server-local
```

For a real shop installation, follow the [production deployment runbook](./docs/real-deployment-guide.md). For a one-computer VM test and additional Windows setup notes, use [the Windows setup guide](./docs/central-server-setup.md). Back up existing data before first server launch.

## Try a local sample checkout on Windows

The steps below are for a one-computer demo database, not the shared shop deployment. Start the manager-capable local app first:

```text
dotnet run --project src/JamiiPos.App/JamiiPos.App.csproj -- --server-local
```

1. On first run, create the manager account with a test PIN.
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
18. Choose **Suppliers & orders** → **Supplier directory**. Add a supplier with its contact details. Supplier records used by products and old documents are kept; edit details rather than deleting the supplier.
19. Open **Purchase orders** → **New order**. Select the supplier, add one or more tracked products, enter quantities and unit costs, and save the draft. Print the order form, then choose **Mark ordered** after sending it. When delivery arrives, choose **Receive into warehouse** and enter only quantities physically delivered; partial deliveries remain due on the order.
20. Open **Goods return notes** → **New return note**. Choose the supplier, give a reason, add the items and quantities from Warehouse, and save/print the draft. Post it only after the goods have physically left; posting reduces Warehouse stock and cannot be undone. The value is an estimate based on recorded buying cost.
21. Open a final invoice and choose **Credit / debit notes**. Issue a credit note to reduce the invoice balance or issue a debit note to increase it. Enter the note amount and reason; for a credit note, enter returned item quantities separately if goods physically came back. A credit that exceeds the unpaid balance records the excess as a refund using the selected payment method. Print or reprint notes from this screen.
22. In **Suppliers & orders** → **Supplier accounts**, select a supplier to view its ledger. Record supplier bills, payments, or supplier-issued credit/debit notes. Bills are account entries only and do not receive stock; use a purchase-order receipt or stock-receiving screen for goods. Cash payments reduce expected drawer cash; M-Pesa and bank transfers do not. Supplier accounts start at zero, so enter existing unpaid bills as starting bill entries.
23. In **Daily report** → **Bankings**, record a deposit date, bank/account label, amount and optional deposit reference. Review the date-filtered register and total. This is for record-keeping only and does not change the expected drawer cash or calculate a bank balance.
24. On the server computer, open **Statements**. Select a customer, supplier or product, choose a date range and generate the statement. Review the on-screen opening and closing balances, then choose **Print** and select a printer or the Windows PDF printer.

The starter data and test PINs are not real shop data. Do not use the sample catalogue for live trading.

## Database notes

- All prices and amounts are stored as whole Kenyan shillings in integer columns.
- Product and sale records use stable IDs; receipt lines retain product-name and price snapshots.
- Sale, stock, and payment history tables are designed to retain reversal records rather than deleting sales.
- Quotations and proforma invoices are stored separately and do not post sales. Final invoices link to the normal sales and stock history; invoice payment dates and users are retained for audit and cash-close calculations.
- Supplier receipts retain their supplier, invoice/delivery reference and unit cost on the stock movement; a later product price change does not overwrite that receipt history.
- Customer invoice notes, supplier bills/payments/notes and supplier cash outflows are separate, permanent account records. Customer credits and debits change only their linked invoice balance; supplier balances are the sum of bills and debit notes minus credit notes and payments. Purchase orders are not supplier bills.
- Customer statement balances include final invoices, invoice payments/refunds, invoice corrections and customer notes. Quotations and proforma invoices do not affect account balances. Customer directory entries are matched by name and phone; printed invoice customer details remain historical snapshots.
- Product statements combine Main Store stock movements with Warehouse receipts and transfers. Transfers are displayed at both locations, with a matching quantity in and out, and do not change the combined stock total.
- Cash bankings are permanent reference records only. They are intentionally excluded from sales, supplier balances and expected till cash; bank account balances are not tracked.
- Supplier account opening balances are not loaded automatically; the selected starting workflow is to begin at zero and enter outstanding supplier bills. Customer credit-note amounts are entered by the manager; returned quantities are recorded separately and restocked to Main Store.
- Database migrations are embedded in `src/JamiiPos.Infrastructure/Database/Migrations` and recorded in `SchemaMigrations`.
