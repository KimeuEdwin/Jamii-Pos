using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App.Printing;

public static class SupplierDocumentPrinter
{
    public static bool PrintPurchaseOrder(PurchaseOrderSnapshot order, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(settings);
        return Print(
            BuildDocument(
                settings,
                "PURCHASE ORDER",
                order.OrderNumber,
                order.CreatedUtc,
                order.SupplierName,
                order.SupplierContact,
                order.SupplierPhone,
                order.SupplierEmail,
                order.SupplierAddress,
                order.StatusLabel,
                order.ExpectedDeliveryDate is DateOnly expected
                    ? $"Expected delivery: {expected:dd MMM yyyy}"
                    : null,
                order.Notes,
                BuildOrderLines(order.Lines),
                order.TotalKes,
                $"Prepared by: {order.CreatedByName}",
                "Supplier acknowledgement: ______________________________    Date: __________________"));
    }

    public static bool PrintSupplierReturn(SupplierReturnSnapshot note, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(settings);
        var postedBy = string.IsNullOrWhiteSpace(note.PostedByName)
            ? null
            : $"Posted by: {note.PostedByName} · {note.PostedUtc?.ToLocalTime():dd MMM yyyy HH:mm}";
        return Print(
            BuildDocument(
                settings,
                "GOODS RETURN NOTE",
                note.ReturnNumber,
                note.CreatedUtc,
                note.SupplierName,
                null,
                note.SupplierPhone,
                null,
                note.SupplierAddress,
                note.StatusLabel,
                $"Reason: {note.Reason}",
                note.Notes,
                BuildReturnLines(note.Lines),
                note.TotalKes,
                $"Supplier reference: {note.SupplierReference ?? "Not provided"}",
                postedBy,
                $"Prepared by: {note.CreatedByName}",
                "Received by supplier: _________________________________    Date: __________________",
                "This note records goods returned and their estimated value. Supplier credit or replacement is handled separately."));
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
        document.PagePadding = new Thickness(42);
        document.ColumnWidth = Math.Max(100, printDialog.PrintableAreaWidth - 84);
        printDialog.PrintDocument(
            ((IDocumentPaginatorSource)document).DocumentPaginator,
            document.Tag?.ToString() ?? "Supplier document");
        return true;
    }

    private static FlowDocument BuildDocument(
        ShopSettings settings,
        string titleText,
        string documentNumber,
        DateTimeOffset createdUtc,
        string supplierName,
        string? contactName,
        string? phone,
        string? email,
        string? address,
        string status,
        string? detail,
        string? notes,
        Table lines,
        long totalKes,
        params string?[] footerLines)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(28, 41, 35)),
            PagePadding = new Thickness(42),
            Tag = $"{titleText} {documentNumber}"
        };
        AddCentered(document, settings.ShopName, 20, FontWeights.Bold);
        AddCentered(document, settings.ShopAddress, 11, FontWeights.Normal);
        if (!string.IsNullOrWhiteSpace(settings.ShopPhone))
        {
            AddCentered(document, $"Phone: {settings.ShopPhone}", 11, FontWeights.Normal);
        }

        AddCentered(document, titleText, 17, FontWeights.Bold, new Thickness(0, 20, 0, 3));
        AddCentered(
            document,
            $"{documentNumber}    Date: {createdUtc.ToLocalTime():dd MMM yyyy HH:mm}    Status: {status}",
            11,
            FontWeights.Normal,
            new Thickness(0, 0, 0, 16));
        AddLabelValue(document, "Supplier", supplierName);
        if (!string.IsNullOrWhiteSpace(contactName))
        {
            AddLabelValue(document, "Contact", contactName);
        }

        if (!string.IsNullOrWhiteSpace(phone))
        {
            AddLabelValue(document, "Phone", phone);
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            AddLabelValue(document, "Email", email);
        }

        if (!string.IsNullOrWhiteSpace(address))
        {
            AddLabelValue(document, "Address", address);
        }

        if (!string.IsNullOrWhiteSpace(detail))
        {
            document.Blocks.Add(new Paragraph(new Run(detail))
            {
                Margin = new Thickness(0, 5, 0, 5)
            });
        }

        document.Blocks.Add(lines);
        var total = new Paragraph
        {
            TextAlignment = TextAlignment.Right,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 8, 0, 12)
        };
        total.Inlines.Add(new Run($"TOTAL VALUE: {FormatKes(totalKes)}"));
        document.Blocks.Add(total);

        if (!string.IsNullOrWhiteSpace(notes))
        {
            AddLabelValue(document, "Notes", notes);
        }

        foreach (var footer in footerLines.Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            document.Blocks.Add(new Paragraph(new Run(footer!))
            {
                Margin = new Thickness(0, 5, 0, 3)
            });
        }

        return document;
    }

    private static Table BuildOrderLines(IReadOnlyList<PurchaseOrderLineSnapshot> lines)
    {
        var table = CreateTable([3.2, 0.8, 0.9, 1.1, 1.2]);
        var rows = new TableRowGroup();
        AddRow(rows, ["Item", "Order qty", "Received", "Unit cost", "Line total"], header: true);
        foreach (var line in lines)
        {
            AddRow(rows,
            [
                line.ProductName,
                line.OrderedQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReceivedQuantity.ToString(CultureInfo.InvariantCulture),
                FormatKes(line.UnitCostKes),
                FormatKes(line.LineTotalKes)
            ]);
        }

        table.RowGroups.Add(rows);
        return table;
    }

    private static Table BuildReturnLines(IReadOnlyList<SupplierReturnLineSnapshot> lines)
    {
        var table = CreateTable([3.5, 0.8, 1.2, 1.4]);
        var rows = new TableRowGroup();
        AddRow(rows, ["Item", "Qty", "Value / unit", "Line value"], header: true);
        foreach (var line in lines)
        {
            AddRow(rows,
            [
                line.ProductName,
                line.Quantity.ToString(CultureInfo.InvariantCulture),
                FormatKes(line.UnitCostKes),
                FormatKes(line.LineTotalKes)
            ]);
        }

        table.RowGroups.Add(rows);
        return table;
    }

    private static Table CreateTable(IReadOnlyList<double> columnWeights)
    {
        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 12, 0, 8)
        };
        foreach (var weight in columnWeights)
        {
            table.Columns.Add(new TableColumn
            {
                Width = new GridLength(weight, GridUnitType.Star)
            });
        }

        return table;
    }

    private static void AddRow(TableRowGroup group, IReadOnlyList<string> values, bool header = false)
    {
        var row = new TableRow
        {
            Background = header ? new SolidColorBrush(Color.FromRgb(243, 246, 242)) : null
        };
        foreach (var (value, index) in values.Select((value, index) => (value, index)))
        {
            var paragraph = new Paragraph(new Run(value))
            {
                Margin = new Thickness(5, 6, 5, 6),
                TextAlignment = index == 0 ? TextAlignment.Left : TextAlignment.Right,
                FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal
            };
            row.Cells.Add(new TableCell(paragraph));
        }

        group.Rows.Add(row);
    }

    private static void AddCentered(
        FlowDocument document,
        string? text,
        double fontSize,
        FontWeight fontWeight,
        Thickness? margin = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        document.Blocks.Add(new Paragraph(new Run(text))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = fontSize,
            FontWeight = fontWeight,
            Margin = margin ?? new Thickness(0, 1, 0, 1)
        });
    }

    private static void AddLabelValue(FlowDocument document, string label, string value)
    {
        var paragraph = new Paragraph
        {
            Margin = new Thickness(0, 2, 0, 2)
        };
        paragraph.Inlines.Add(new Run($"{label}: ") { FontWeight = FontWeights.Bold });
        paragraph.Inlines.Add(new Run(value));
        document.Blocks.Add(paragraph);
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
