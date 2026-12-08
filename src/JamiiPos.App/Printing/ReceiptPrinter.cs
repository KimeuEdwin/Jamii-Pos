using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App.Printing;

public static class ReceiptPrinter
{
    private const double FontSize = 10;

    public static bool Print(ReceiptSnapshot receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        var printDialog = new PrintDialog();
        if (printDialog.ShowDialog() != true)
        {
            return false;
        }

        var pageWidth = printDialog.PrintableAreaWidth;
        if (!double.IsFinite(pageWidth) || pageWidth <= 0)
        {
            throw new InvalidOperationException("The selected printer did not report a usable paper width.");
        }

        var pageHeight = printDialog.PrintableAreaHeight;
        if (!double.IsFinite(pageHeight) || pageHeight <= 0)
        {
            pageHeight = 1_584;
        }

        var document = CreateDocument(receipt, pageWidth, pageHeight);
        printDialog.PrintDocument(
            ((IDocumentPaginatorSource)document).DocumentPaginator,
            $"Jamii receipt {receipt.ReceiptNumber}");
        return true;
    }

    private static FlowDocument CreateDocument(
        ReceiptSnapshot receipt,
        double pageWidth,
        double pageHeight)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = FontSize,
            PageWidth = pageWidth,
            PageHeight = pageHeight,
            PagePadding = new Thickness(8),
            ColumnWidth = Math.Max(1, pageWidth - 16),
            TextAlignment = TextAlignment.Left
        };

        AddParagraph(document, receipt.ShopName, 15, FontWeights.Bold, TextAlignment.Center);
        AddParagraph(
            document,
            $"Address: {(string.IsNullOrWhiteSpace(receipt.ShopAddress) ? "Machakos, Kenya" : receipt.ShopAddress)}",
            FontSize,
            FontWeights.Normal,
            TextAlignment.Center);
        AddParagraph(
            document,
            $"Phone: {(string.IsNullOrWhiteSpace(receipt.ShopPhone) ? "Not configured" : receipt.ShopPhone)}",
            FontSize,
            FontWeights.Normal,
            TextAlignment.Center);

        AddParagraph(document, "SALES RECEIPT", 12, FontWeights.Bold, TextAlignment.Center);
        AddRule(document, pageWidth);
        AddParagraph(document, $"Receipt: {receipt.ReceiptNumber}");
        AddParagraph(document, $"Date: {receipt.OccurredUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture)}");
        AddParagraph(document, $"Cashier: {receipt.CashierName}");
        AddRule(document, pageWidth);

        foreach (var line in receipt.Lines)
        {
            AddParagraph(document, $"{line.Quantity} x {line.ProductName}");
            AddParagraph(document, $"{FormatKes(line.UnitPriceKes)} each     {FormatKes(line.LineTotalKes)}");
            if (line.DiscountKes > 0)
            {
                AddParagraph(document, $"  Line discount: -{FormatKes(line.DiscountKes)}");
            }
        }

        AddRule(document, pageWidth);
        AddTotal(document, "Subtotal", receipt.SubtotalKes);
        AddDeduction(document, "Line discounts", receipt.LineDiscountKes);
        AddDeduction(document, "Sale discount", receipt.SaleDiscountKes);
        AddTotal(document, "TOTAL", receipt.TotalKes, bold: true);
        AddParagraph(document, $"Payment: {receipt.PaymentMethod}");
        AddTotal(document, "Cash received", receipt.CashReceivedKes);
        AddTotal(document, "Change", receipt.ChangeKes);
        AddRule(document, pageWidth);
        AddParagraph(document, "Thank you for shopping with us!", FontSize, FontWeights.SemiBold, TextAlignment.Center);
        AddParagraph(document, "KRA eTIMS invoice details: reserved for future integration", 8);
        AddParagraph(document, string.Empty);
        AddParagraph(document, string.Empty);
        return document;
    }

    private static void AddTotal(FlowDocument document, string label, long amountKes, bool bold = false)
    {
        AddParagraph(
            document,
            $"{label}: {FormatKes(amountKes)}",
            bold ? 12 : FontSize,
            bold ? FontWeights.Bold : FontWeights.Normal);
    }

    private static void AddDeduction(FlowDocument document, string label, long amountKes) =>
        AddParagraph(document, $"{label}: -{FormatKes(amountKes)}");

    private static void AddRule(FlowDocument document, double pageWidth)
    {
        var characterCount = Math.Clamp((int)(pageWidth / (FontSize * 0.62)), 24, 64);
        AddParagraph(document, new string('-', characterCount));
    }

    private static void AddParagraph(
        FlowDocument document,
        string text,
        double fontSize = FontSize,
        FontWeight? fontWeight = null,
        TextAlignment alignment = TextAlignment.Left)
    {
        var paragraph = new Paragraph(new Run(text))
        {
            FontSize = fontSize,
            FontWeight = fontWeight ?? FontWeights.Normal,
            TextAlignment = alignment,
            Margin = new Thickness(0, 0, 0, 3),
            KeepTogether = false
        };
        document.Blocks.Add(paragraph);
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
