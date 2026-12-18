using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class PurchaseOrderEditorWindow : Window
{
    private readonly PosUser _manager;
    private readonly PurchaseOrderSnapshot? _existingOrder;
    private readonly ObservableCollection<OrderDraftLine> _lines = [];

    public PurchaseOrderEditorWindow(PosUser manager, PurchaseOrderSnapshot? existingOrder)
    {
        InitializeComponent();
        _manager = manager;
        _existingOrder = existingOrder;
        LinesGrid.ItemsSource = _lines;

        try
        {
            SupplierBox.ItemsSource = App.Suppliers.FindSuppliers();
            ProductBox.ItemsSource = App.WarehouseInventory.FindProducts()
                .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (existingOrder is not null)
            {
                Title = $"Edit draft · {existingOrder.OrderNumber}";
                SupplierBox.SelectedItem = SupplierBox.Items
                    .OfType<SupplierRecord>()
                    .FirstOrDefault(supplier => supplier.SupplierId == existingOrder.SupplierId);
                ExpectedDatePicker.SelectedDate = existingOrder.ExpectedDeliveryDate?.ToDateTime(TimeOnly.MinValue);
                NotesBox.Text = existingOrder.Notes ?? string.Empty;
                foreach (var line in existingOrder.Lines)
                {
                    var product = ProductBox.Items
                        .OfType<WarehouseProduct>()
                        .FirstOrDefault(item => item.ProductId == line.ProductId);
                    if (product is not null)
                    {
                        _lines.Add(new OrderDraftLine(product, line.OrderedQuantity, line.UnitCostKes));
                    }
                }
            }

            UpdateTotal();
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not load suppliers or tracked products: {exception.Message}";
        }
    }

    public PurchaseOrderSnapshot? SavedOrder { get; private set; }

    private void ProductBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProductBox.SelectedItem is WarehouseProduct product)
        {
            UnitCostBox.Text = product.PurchasePriceKes.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void AddLine_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (ProductBox.SelectedItem is not WarehouseProduct product)
        {
            ErrorText.Text = "Choose a tracked product.";
            return;
        }

        if (!int.TryParse(QuantityBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            ErrorText.Text = "Order quantity must be a whole number greater than zero.";
            return;
        }

        if (!long.TryParse(UnitCostBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var unitCost)
            || unitCost < 0)
        {
            ErrorText.Text = "Unit cost must be a non-negative whole number of Kenyan shillings.";
            return;
        }

        if (_lines.Any(line => line.Product.ProductId == product.ProductId))
        {
            ErrorText.Text = "This product is already on the order. Remove it first if you need to change its quantity or cost.";
            return;
        }

        try
        {
            _lines.Add(new OrderDraftLine(product, quantity, unitCost));
            UpdateTotal();
            QuantityBox.Clear();
            ProductBox.Focus();
        }
        catch (OverflowException)
        {
            ErrorText.Text = "The order line total exceeds the supported amount.";
        }
    }

    private void RemoveLine_Click(object sender, RoutedEventArgs e)
    {
        if (LinesGrid.SelectedItem is not OrderDraftLine line)
        {
            ErrorText.Text = "Select an order line to remove.";
            return;
        }

        _lines.Remove(line);
        UpdateTotal();
        ErrorText.Text = string.Empty;
    }

    private void SaveDraft_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (SupplierBox.SelectedItem is not SupplierRecord supplier)
        {
            ErrorText.Text = "Choose a supplier from the directory.";
            return;
        }

        if (_lines.Count == 0)
        {
            ErrorText.Text = "Add at least one product to the order.";
            return;
        }

        try
        {
            SavedOrder = App.SupplierPurchasing.SaveDraft(new SavePurchaseOrderDraftRequest(
                _manager.UserId,
                _existingOrder?.PurchaseOrderId,
                supplier.SupplierId,
                ExpectedDatePicker.SelectedDate is DateTime expectedDate
                    ? DateOnly.FromDateTime(expectedDate)
                    : null,
                NotesBox.Text,
                _lines.Select(line => new PurchaseOrderLineRequest(
                    line.Product.ProductId,
                    line.Quantity,
                    line.UnitCostKes)).ToArray()));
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
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not save the purchase order: {exception.Message}";
        }
        catch (OverflowException exception)
        {
            ErrorText.Text = exception.Message;
        }
    }

    private void UpdateTotal()
    {
        var total = _lines.Aggregate(0L, (sum, line) => checked(sum + line.TotalKes));
        TotalText.Text = $"Order total: KES {total.ToString("N0", CultureInfo.InvariantCulture)}";
    }

    private sealed record OrderDraftLine(WarehouseProduct Product, int Quantity, long UnitCostKes)
    {
        public long TotalKes => checked((long)Quantity * UnitCostKes);
    }
}
