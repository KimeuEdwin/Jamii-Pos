using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App.Printing;

public static class StatementPrinter
{
    public static bool PrintAccountStatement(
        AccountStatementSnapshot statement,
        string accountType,
        ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountType);
        ArgumentNullException.ThrowIfNull(settings);
        var document = CreateDocument(settings, $"{accountType.ToUpperInvariant()} STATEMENT");
        AddParagraph(document, statement.AccountName, 15, FontWeights.Bold);
        if (!string.IsNullOrWhiteSpace(statement.Phone))
        {
            AddParagraph(document, $"Phone: {statement.Phone}", 10, FontWeights.Normal);
        }

        AddParagraph(
            document,
            $"Period: {statement.FromDate:dd MMM yyyy} to {statement.ToDate:dd MMM yyyy}",
            10,
            FontWeights.Normal,
            new Thickness(0, 4, 0, 10));

        var table = CreateTable([1.2, 1.4, 1.3, 2.4, 1.1, 1.1, 1.3]);
        AddRow(table, ["DATE", "DOCUMENT", "TYPE", "DESCRIPTION", "DEBIT", "CREDIT", "BALANCE"], header: true);
        AddRow(table, [
            "", "", "", "Opening balance", "", "",
            FormatKes(statement.OpeningBalanceKes)
        ]);
        foreach (var entry in statement.Entries)
        {
            AddRow(table, [
                entry.EntryDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
                entry.DocumentNumber,
                entry.EntryType,
                entry.Description,
                FormatKes(entry.DebitKes),
                FormatKes(entry.CreditKes),
                FormatKes(entry.BalanceKes)
            ]);
        }

        AddRow(table, ["", "", "", "Closing balance", "", "", FormatKes(statement.ClosingBalanceKes)], header: true);
        document.Blocks.Add(table);
        AddParagraph(
            document,
            accountType.Equals("customer", StringComparison.OrdinalIgnoreCase)
                ? "A positive balance is due from the customer."
                : "A positive balance is payable to the supplier.",
            9,
            FontWeights.Normal,
            new Thickness(0, 8, 0, 0));
        return Print(document);
    }

    public static bool PrintProductStatement(ProductStatementSnapshot statement, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(settings);
        var document = CreateDocument(settings, "PRODUCT STOCK STATEMENT");
        AddParagraph(document, statement.ProductName, 15, FontWeights.Bold);
        AddParagraph(
            document,
            $"Period: {statement.FromDate:dd MMM yyyy} to {statement.ToDate:dd MMM yyyy}",
            10,
            FontWeights.Normal,
            new Thickness(0, 4, 0, 8));
        AddParagraph(
            document,
            $"Opening stock — Main Store: {statement.OpeningMainStoreQuantity:N0}    "
            + $"Warehouse: {statement.OpeningWarehouseQuantity:N0}",
            10,
            FontWeights.SemiBold,
            new Thickness(0, 0, 0, 8));

        var table = CreateTable([1.2, 1.1, 1.7, 2.3, 0.8, 1.1, 1.1]);
        AddRow(table, ["DATE / TIME", "LOCATION", "MOVEMENT", "REFERENCE / REASON", "QTY", "STORE", "WAREHOUSE"], header: true);
        foreach (var entry in statement.Entries)
        {
            AddRow(table, [
                entry.OccurredUtc.ToLocalTime().ToString("dd MMM yy HH:mm", CultureInfo.InvariantCulture),
                entry.Location,
                entry.MovementLabel,
                entry.Description,
                entry.QuantityDelta.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture),
                entry.MainStoreBalance.ToString("N0", CultureInfo.InvariantCulture),
                entry.WarehouseBalance.ToString("N0", CultureInfo.InvariantCulture)
            ]);
        }

        document.Blocks.Add(table);
        AddParagraph(
            document,
            $"Closing stock — Main Store: {statement.ClosingMainStoreQuantity:N0}    "
            + $"Warehouse: {statement.ClosingWarehouseQuantity:N0}",
            11,
            FontWeights.Bold,
            new Thickness(0, 8, 0, 0));
        return Print(document);
    }

    private static FlowDocument CreateDocument(ShopSettings settings, string title)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 9,
            Foreground = new SolidColorBrush(Color.FromRgb(28, 41, 35)),
            PagePadding = new Thickness(32),
            Tag = title
        };
        AddParagraph(document, settings.ShopName, 19, FontWeights.Bold, alignment: TextAlignment.Center);
        if (!string.IsNullOrWhiteSpace(settings.ShopAddress))
        {
            AddParagraph(document, settings.ShopAddress, 9, FontWeights.Normal, alignment: TextAlignment.Center);
        }

        if (!string.IsNullOrWhiteSpace(settings.ShopPhone))
        {
            AddParagraph(document, $"Phone: {settings.ShopPhone}", 9, FontWeights.Normal, alignment: TextAlignment.Center);
        }

        AddParagraph(document, title, 15, FontWeights.Bold, new Thickness(0, 15, 0, 4), TextAlignment.Center);
        return document;
    }

    private static Table CreateTable(IReadOnlyList<double> columnWidths)
    {
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        foreach (var width in columnWidths)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(width, GridUnitType.Star) });
        }

        table.RowGroups.Add(new TableRowGroup());
        return table;
    }

    private static void AddRow(Table table, IReadOnlyList<string> values, bool header = false)
    {
        var row = new TableRow
        {
            Background = header ? new SolidColorBrush(Color.FromRgb(232, 241, 238)) : Brushes.White,
            FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal
        };
        foreach (var value in values)
        {
            row.Cells.Add(new TableCell(new Paragraph(new Run(value))
            {
                Margin = new Thickness(0)
            })
            {
                Padding = new Thickness(4),
                BorderBrush = Brushes.Gainsboro,
                BorderThickness = new Thickness(0, 0, 0, 1)
            });
        }

        table.RowGroups[0].Rows.Add(row);
    }

    private static void AddParagraph(
        FlowDocument document,
        string text,
        double fontSize,
        FontWeight weight,
        Thickness? margin = null,
        TextAlignment alignment = TextAlignment.Left)
    {
        document.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = fontSize,
            FontWeight = weight,
            Margin = margin ?? new Thickness(0),
            TextAlignment = alignment
        });
    }

    private static bool Print(FlowDocument document)
    {
        var printDialog = new PrintDialog();
        if (printDialog.ShowDialog() != true)
        {
            return false;
        }

        document.PageWidth = printDialog.PrintableAreaWidth;
        document.PageHeight = printDialog.PrintableAreaHeight;
        document.PagePadding = new Thickness(30);
        document.ColumnWidth = Math.Max(100, printDialog.PrintableAreaWidth - 60);
        printDialog.PrintDocument(
            ((IDocumentPaginatorSource)document).DocumentPaginator,
            document.Tag?.ToString() ?? "AKILI POS statement");
        return true;
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
