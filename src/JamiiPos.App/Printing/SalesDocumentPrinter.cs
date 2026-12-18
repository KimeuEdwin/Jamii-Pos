using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App.Printing;

public static class SalesDocumentPrinter
{
    public static bool Print(SalesDocumentSnapshot document, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);

        var printDialog = new PrintDialog();
        if (printDialog.ShowDialog() != true)
        {
            return false;
        }

        var flowDocument = BuildDocument(document, settings);
        flowDocument.PageWidth = printDialog.PrintableAreaWidth;
        flowDocument.PageHeight = printDialog.PrintableAreaHeight;
        flowDocument.PagePadding = new Thickness(42);
        flowDocument.ColumnWidth = Math.Max(100, printDialog.PrintableAreaWidth - 84);
        printDialog.PrintDocument(
            ((IDocumentPaginatorSource)flowDocument).DocumentPaginator,
            $"{document.TypeLabel} {document.DocumentNumber}");
        return true;
    }

    private static FlowDocument BuildDocument(
        SalesDocumentSnapshot document,
        ShopSettings settings)
    {
        var flow = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(28, 41, 35)),
            PagePadding = new Thickness(42)
        };

        var title = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2)
        };
        title.Inlines.Add(new Run(settings.ShopName)
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold
        });
        flow.Blocks.Add(title);

        if (!string.IsNullOrWhiteSpace(settings.ShopAddress))
        {
            flow.Blocks.Add(Centered(settings.ShopAddress));
        }

        if (!string.IsNullOrWhiteSpace(settings.ShopPhone))
        {
            flow.Blocks.Add(Centered($"Phone: {settings.ShopPhone}"));
        }

        var documentTitle = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 18, 0, 4)
        };
        var printedTitle = document.Status == "corrected"
            ? $"CORRECTED · {document.TypeLabel.ToUpperInvariant()}"
            : document.TypeLabel.ToUpperInvariant();
        documentTitle.Inlines.Add(new Run(printedTitle)
        {
            FontSize = 16,
            FontWeight = FontWeights.Bold
        });
        flow.Blocks.Add(documentTitle);
        flow.Blocks.Add(new Paragraph(new Run(
            $"Document no: {document.DocumentNumber}    Date: {document.CreatedUtc.ToLocalTime():dd MMM yyyy HH:mm}"))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14)
        });

        flow.Blocks.Add(new Paragraph
        {
            Inlines =
            {
                new Run("Bill to: ") { FontWeight = FontWeights.Bold },
                new Run(document.CustomerName)
            },
            Margin = new Thickness(0, 0, 0, 3)
        });
        flow.Blocks.Add(new Paragraph(new Run($"Phone: {document.CustomerPhone}"))
        {
            Margin = new Thickness(0, 0, 0, 3)
        });
        if (!string.IsNullOrWhiteSpace(document.CustomerAddress))
        {
            flow.Blocks.Add(new Paragraph(new Run($"Address: {document.CustomerAddress}"))
            {
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        flow.Blocks.Add(BuildLinesTable(document.Lines));
        AddAmountLine(flow, "Subtotal", document.SubtotalKes);
        AddAmountLine(flow, "Line discounts", document.LineDiscountKes);
        AddAmountLine(flow, "Sale discount", document.SaleDiscountKes);
        AddAmountLine(flow, "TOTAL", document.TotalKes, emphasized: true);

        if (document.Type == SalesDocumentType.Invoice)
        {
            AddAmountLine(flow, "Paid", document.PaidKes);
            AddAmountLine(flow, "Credit notes", document.CreditNotesKes);
            AddAmountLine(flow, "Debit notes", document.DebitNotesKes);
            AddAmountLine(flow, "Balance due", document.BalanceKes, emphasized: true);
            if (document.DueDate is DateOnly dueDate)
            {
                flow.Blocks.Add(new Paragraph(new Run($"Due date: {dueDate:dd MMM yyyy}")));
            }

            if (document.Payments.Count > 0)
            {
                flow.Blocks.Add(new Paragraph(new Run("Payments received"))
                {
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 12, 0, 4)
                });
                foreach (var payment in document.Payments)
                {
                    var reference = string.IsNullOrWhiteSpace(payment.Reference)
                        ? string.Empty
                        : $" · Ref: {payment.Reference}";
                    var direction = payment.Direction == "out" ? "Refunded" : "Received";
                    flow.Blocks.Add(new Paragraph(new Run(
                        $"{direction} · {payment.OccurredUtc.ToLocalTime():dd MMM yyyy} · {payment.Method} · "
                        + $"{FormatKes(payment.AmountKes)}{reference}"))
                    {
                        Margin = new Thickness(0, 1, 0, 1)
                    });
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(document.Notes))
        {
            flow.Blocks.Add(new Paragraph(new Run($"Notes: {document.Notes}"))
            {
                Margin = new Thickness(0, 12, 0, 4)
            });
        }

        flow.Blocks.Add(new Paragraph(new Run(
            document.Type == SalesDocumentType.Invoice
                ? "Commercial invoice — not a KRA/eTIMS tax invoice."
                : "This document is not a tax invoice."))
        {
            TextAlignment = TextAlignment.Center,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 20, 0, 3)
        });
        flow.Blocks.Add(Centered("KRA/eTIMS integration is not included in this phase."));
        return flow;
    }

    private static Table BuildLinesTable(IReadOnlyList<SalesDocumentLineSnapshot> lines)
    {
        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 8, 0, 8)
        };
        table.Columns.Add(new TableColumn { Width = new GridLength(4, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(0.7, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.3, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(1.3, GridUnitType.Star) });
        var rows = new TableRowGroup();
        var header = new TableRow { Background = new SolidColorBrush(Color.FromRgb(243, 246, 242)) };
        AddCell(header, "Item", true);
        AddCell(header, "Qty", true, TextAlignment.Right);
        AddCell(header, "Unit price", true, TextAlignment.Right);
        AddCell(header, "Amount", true, TextAlignment.Right);
        rows.Rows.Add(header);

        foreach (var line in lines)
        {
            var row = new TableRow();
            AddCell(row, line.ProductName);
            AddCell(row, line.Quantity.ToString(CultureInfo.InvariantCulture), alignRight: true);
            AddCell(row, FormatKes(line.UnitPriceKes), alignRight: true);
            AddCell(row, FormatKes(line.LineTotalKes), alignRight: true);
            rows.Rows.Add(row);

            if (line.DiscountKes > 0)
            {
                var discountRow = new TableRow();
                AddCell(discountRow, "  Line discount");
                AddCell(discountRow, string.Empty);
                AddCell(discountRow, string.Empty);
                AddCell(discountRow, $"-{FormatKes(line.DiscountKes)}", alignRight: true);
                rows.Rows.Add(discountRow);
            }
        }

        table.RowGroups.Add(rows);
        return table;
    }

    private static void AddCell(
        TableRow row,
        string text,
        bool bold = false,
        TextAlignment alignment = TextAlignment.Left,
        bool alignRight = false)
    {
        var paragraph = new Paragraph(new Run(text))
        {
            Margin = new Thickness(5, 6, 5, 6),
            TextAlignment = alignRight ? TextAlignment.Right : alignment,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        row.Cells.Add(new TableCell(paragraph));
    }

    private static void AddAmountLine(
        FlowDocument flow,
        string label,
        long amountKes,
        bool emphasized = false)
    {
        var paragraph = new Paragraph
        {
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 2, 0, 2),
            FontWeight = emphasized ? FontWeights.Bold : FontWeights.Normal,
            FontSize = emphasized ? 13 : 11
        };
        paragraph.Inlines.Add(new Run($"{label}: {FormatKes(amountKes)}"));
        flow.Blocks.Add(paragraph);
    }

    private static Paragraph Centered(string text) => new(new Run(text))
    {
        TextAlignment = TextAlignment.Center,
        Margin = new Thickness(0, 1, 0, 1)
    };

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
