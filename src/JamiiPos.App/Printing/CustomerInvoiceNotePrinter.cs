using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App.Printing;

public static class CustomerInvoiceNotePrinter
{
    public static bool Print(CustomerInvoiceNoteSnapshot note, ShopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(settings);

        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        var document = BuildDocument(note, settings);
        document.PageWidth = dialog.PrintableAreaWidth;
        document.PageHeight = dialog.PrintableAreaHeight;
        document.PagePadding = new Thickness(42);
        document.ColumnWidth = Math.Max(100, dialog.PrintableAreaWidth - 84);
        dialog.PrintDocument(
            ((IDocumentPaginatorSource)document).DocumentPaginator,
            $"{note.TypeLabel} {note.NoteNumber}");
        return true;
    }

    private static FlowDocument BuildDocument(
        CustomerInvoiceNoteSnapshot note,
        ShopSettings settings)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(28, 41, 35)),
            PagePadding = new Thickness(42)
        };
        AddCentered(document, settings.ShopName, 20, FontWeights.Bold);
        AddCentered(document, settings.ShopAddress, 11, FontWeights.Normal);
        if (!string.IsNullOrWhiteSpace(settings.ShopPhone))
        {
            AddCentered(document, $"Phone: {settings.ShopPhone}", 11, FontWeights.Normal);
        }

        AddCentered(document, note.TypeLabel.ToUpperInvariant(), 17, FontWeights.Bold, new Thickness(0, 20, 0, 3));
        AddCentered(
            document,
            $"{note.NoteNumber}    Date: {note.CreatedUtc.ToLocalTime():dd MMM yyyy HH:mm}",
            11,
            FontWeights.Normal,
            new Thickness(0, 0, 0, 16));
        AddLabelValue(document, "Customer", note.CustomerName);
        AddLabelValue(document, "Phone", note.CustomerPhone);
        AddLabelValue(document, "Final invoice", note.InvoiceNumber);
        AddLabelValue(document, "Reason", note.Reason);

        if (note.ReturnedItems.Count > 0)
        {
            document.Blocks.Add(new Paragraph(new Run("Goods returned to Main Store"))
            {
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 12, 0, 4)
            });
            foreach (var item in note.ReturnedItems)
            {
                document.Blocks.Add(new Paragraph(new Run(
                    $"{item.ProductName} · Qty {item.Quantity.ToString(CultureInfo.InvariantCulture)}"))
                {
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }
        }

        AddAmount(document, "NOTE AMOUNT", note.AmountKes, bold: true);
        if (note.RefundAmountKes > 0)
        {
            AddAmount(document, "Refund recorded", note.RefundAmountKes);
            AddLabelValue(document, "Refund method", note.RefundMethod ?? "Not recorded");
        }

        AddLabelValue(document, "Issued by", note.CreatedByName);
        document.Blocks.Add(new Paragraph(new Run(
            "This commercial account note is linked to the final invoice shown above."))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 20, 0, 3)
        });
        return document;
    }

    private static void AddLabelValue(FlowDocument document, string label, string value)
    {
        var paragraph = new Paragraph
        {
            Margin = new Thickness(0, 3, 0, 3)
        };
        paragraph.Inlines.Add(new Run($"{label}: ") { FontWeight = FontWeights.Bold });
        paragraph.Inlines.Add(new Run(value));
        document.Blocks.Add(paragraph);
    }

    private static void AddAmount(FlowDocument document, string label, long amountKes, bool bold = false)
    {
        var paragraph = new Paragraph
        {
            TextAlignment = TextAlignment.Right,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            FontSize = bold ? 14 : 11,
            Margin = new Thickness(0, 6, 0, 3)
        };
        paragraph.Inlines.Add(new Run(
            $"{label}: KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}"));
        document.Blocks.Add(paragraph);
    }

    private static void AddCentered(
        FlowDocument document,
        string? text,
        double fontSize,
        FontWeight weight,
        Thickness? margin = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        document.Blocks.Add(new Paragraph(new Run(text)
        {
            FontSize = fontSize,
            FontWeight = weight
        })
        {
            TextAlignment = TextAlignment.Center,
            Margin = margin ?? new Thickness(0, 1, 0, 1)
        });
    }
}
