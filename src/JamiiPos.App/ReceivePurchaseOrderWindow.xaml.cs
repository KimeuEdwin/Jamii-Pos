using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class ReceivePurchaseOrderWindow : Window
{
    private readonly PosUser _manager;
    private readonly PurchaseOrderSnapshot _order;
    private readonly IReadOnlyList<ReceiveLineViewModel> _lines;

    public ReceivePurchaseOrderWindow(PosUser manager, PurchaseOrderSnapshot order)
    {
        InitializeComponent();
        _manager = manager;
        _order = order;
        _lines = order.Lines
            .Where(line => line.OutstandingQuantity > 0)
            .Select(line => new ReceiveLineViewModel(
                line.PurchaseOrderLineId,
                line.ProductName,
                line.OrderedQuantity,
                line.ReceivedQuantity,
                line.OutstandingQuantity,
                line.UnitCostKes))
            .ToArray();
        LinesGrid.ItemsSource = _lines;
        OrderTitleText.Text = $"Receive {order.OrderNumber}";
        SupplierText.Text = order.SupplierName;
    }

    public PurchaseOrderReceiptResult? Receipt { get; private set; }

    private void Receive_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        LinesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);

        var receivedLines = new List<ReceivePurchaseOrderLineRequest>();
        foreach (var line in _lines)
        {
            if (!int.TryParse(
                    line.QuantityToReceive,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var quantity)
                || quantity < 0)
            {
                ErrorText.Text = $"Enter a whole number of zero or more for {line.ProductName}.";
                return;
            }

            if (quantity > line.OutstandingQuantity)
            {
                ErrorText.Text =
                    $"Only {line.OutstandingQuantity} unit(s) of {line.ProductName} remain on this order.";
                return;
            }

            if (quantity > 0)
            {
                receivedLines.Add(new ReceivePurchaseOrderLineRequest(line.PurchaseOrderLineId, quantity));
            }
        }

        if (receivedLines.Count == 0)
        {
            ErrorText.Text = "Enter at least one quantity that was physically delivered.";
            return;
        }

        try
        {
            Receipt = App.SupplierPurchasing.ReceivePurchaseOrder(new ReceivePurchaseOrderRequest(
                _manager.UserId,
                _order.PurchaseOrderId,
                SupplierReferenceBox.Text,
                receivedLines));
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
            ErrorText.Text = $"Could not receive the order: {exception.Message}";
        }
    }

    private sealed class ReceiveLineViewModel(
        Guid purchaseOrderLineId,
        string productName,
        int orderedQuantity,
        int receivedQuantity,
        int outstandingQuantity,
        long unitCostKes)
    {
        public Guid PurchaseOrderLineId { get; } = purchaseOrderLineId;
        public string ProductName { get; } = productName;
        public int OrderedQuantity { get; } = orderedQuantity;
        public int ReceivedQuantity { get; } = receivedQuantity;
        public int OutstandingQuantity { get; } = outstandingQuantity;
        public long UnitCostKes { get; } = unitCostKes;
        public string QuantityToReceive { get; set; } = "0";
    }
}
