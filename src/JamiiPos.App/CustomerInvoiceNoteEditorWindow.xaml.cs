using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class CustomerInvoiceNoteEditorWindow : Window
{
    private readonly PosUser _manager;
    private readonly SalesDocumentSnapshot _invoice;
    private readonly CustomerInvoiceNoteType _type;
    private readonly IReadOnlyList<ReturnableItemChoice> _returnableItems;

    public CustomerInvoiceNoteEditorWindow(
        PosUser manager,
        SalesDocumentSnapshot invoice,
        CustomerInvoiceNoteType type)
    {
        InitializeComponent();
        _manager = manager;
        _invoice = invoice;
        _type = type;
        TitleText.Text = type == CustomerInvoiceNoteType.Credit
            ? "Issue customer credit note"
            : "Issue customer debit note";
        InvoiceText.Text = $"{invoice.DocumentNumber} · {invoice.CustomerName} · {invoice.CustomerPhone}";
        BalanceText.Text = $"Current invoice balance: {FormatKes(invoice.BalanceKes)}";
        SaveButton.Content = type == CustomerInvoiceNoteType.Credit
            ? "Issue credit note"
            : "Issue debit note";
        RefundMethodBox.ItemsSource = new[] { "cash", "M-Pesa", "other" };
        RefundMethodBox.SelectedIndex = 0;
        _returnableItems = invoice.Lines
            .Select(line => new ReturnableItemChoice(
                line.DocumentLineId,
                line.ProductName,
                line.Quantity))
            .ToArray();
        ReturnedItemsGrid.ItemsSource = _returnableItems;
        if (type == CustomerInvoiceNoteType.Debit)
        {
            ReturnedItemsPanel.Visibility = Visibility.Collapsed;
        }

        UpdateRefundPreview();
    }

    public CustomerInvoiceNoteSnapshot? SavedNote { get; private set; }

    private void AmountBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateRefundPreview();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (!long.TryParse(
                AmountBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var amountKes)
            || amountKes <= 0)
        {
            ErrorText.Text = "Enter a note amount as a positive whole number of shillings.";
            return;
        }

        ReturnedItemsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ReturnedItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var returnedItems = new List<CustomerReturnLineRequest>();
        if (_type == CustomerInvoiceNoteType.Credit)
        {
            foreach (var item in _returnableItems)
            {
                if (!int.TryParse(
                        item.QuantityToReturnText,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var quantity)
                    || quantity < 0
                    || quantity > item.InvoicedQuantity)
                {
                    ErrorText.Text =
                        $"Enter a whole number from zero to {item.InvoicedQuantity} for {item.ProductName}.";
                    return;
                }

                if (quantity > 0)
                {
                    returnedItems.Add(new CustomerReturnLineRequest(
                        item.InvoiceDocumentLineId,
                        quantity));
                }
            }
        }

        var refundAmount = _type == CustomerInvoiceNoteType.Credit
            ? Math.Max(0, amountKes - _invoice.BalanceKes)
            : 0;
        var refundMethod = refundAmount > 0
            ? RefundMethodBox.SelectedItem?.ToString()
            : null;
        var confirmText = _type == CustomerInvoiceNoteType.Credit
            ? $"Issue this credit note for {FormatKes(amountKes)}?"
                + (returnedItems.Count > 0
                    ? $" {returnedItems.Sum(item => item.Quantity)} returned unit(s) will be added to Main Store."
                    : string.Empty)
                + (refundAmount > 0
                    ? $" A refund of {FormatKes(refundAmount)} will be recorded by {refundMethod}."
                    : string.Empty)
                + " This record cannot be deleted."
            : $"Issue this debit note for {FormatKes(amountKes)}? "
                + "It increases the amount due and cannot be deleted.";
        if (MessageBox.Show(
                this,
                confirmText,
                "Confirm customer note",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SavedNote = App.CustomerInvoiceNotes.Create(new CreateCustomerInvoiceNoteRequest(
                _manager.UserId,
                _invoice.DocumentId,
                _type,
                amountKes,
                ReasonBox.Text,
                refundMethod,
                returnedItems));
            DialogResult = true;
        }
        catch (ArgumentException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (OverflowException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not issue the note: {exception.Message}";
        }
    }

    private void UpdateRefundPreview()
    {
        if (RefundPreviewText is null || _type != CustomerInvoiceNoteType.Credit)
        {
            return;
        }

        var refund = long.TryParse(
                AmountBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var amountKes)
            ? Math.Max(0, amountKes - _invoice.BalanceKes)
            : 0;
        RefundPreviewText.Text = refund > 0
            ? $"Refund to record: {FormatKes(refund)}"
            : "No refund is due; the credit will reduce the invoice balance.";
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";

    private sealed class ReturnableItemChoice(
        Guid invoiceDocumentLineId,
        string productName,
        int invoicedQuantity)
    {
        public Guid InvoiceDocumentLineId { get; } = invoiceDocumentLineId;
        public string ProductName { get; } = productName;
        public int InvoicedQuantity { get; } = invoicedQuantity;
        public string QuantityToReturnText { get; set; } = "0";
    }
}
