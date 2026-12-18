using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class WarehouseControlPage : UserControl
{
    private readonly PosUser _manager;
    private WarehouseProduct? _selectedProduct;

    public WarehouseControlPage(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        SupplierBox.ItemsSource = App.Suppliers.FindSuppliers();
        RefreshProducts();
        RefreshHistory();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProducts();

    private void ProductsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedProduct = ProductsGrid.SelectedItem as WarehouseProduct;
        if (_selectedProduct is null)
        {
            SelectedProductText.Text = "Select a tracked product";
            SelectedStockText.Text = string.Empty;
            return;
        }

        SelectedProductText.Text = $"{_selectedProduct.Name} · {_selectedProduct.Category}";
        SelectedStockText.Text =
            $"Warehouse: {_selectedProduct.WarehouseQuantity}    Main Store: {_selectedProduct.MainStoreQuantity}";
        SupplierBox.SelectedItem = SupplierBox.Items
            .OfType<SupplierRecord>()
            .FirstOrDefault(supplier =>
                string.Equals(supplier.Name, _selectedProduct.SupplierName, StringComparison.OrdinalIgnoreCase));
        UnitCostBox.Text = _selectedProduct.PurchasePriceKes.ToString(CultureInfo.InvariantCulture);
    }

    private void SaveReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct is null)
        {
            ShowError("Select a tracked product first.");
            return;
        }

        if (SupplierBox.SelectedItem is not SupplierRecord supplier)
        {
            ShowError("Choose a supplier. Add new suppliers in Suppliers & orders.");
            return;
        }

        if (!int.TryParse(ReceiptQuantityBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            ShowError("Quantity received must be a whole number greater than zero.");
            return;
        }

        if (!long.TryParse(UnitCostBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var unitCost)
            || unitCost < 0)
        {
            ShowError("Unit buying cost must be a non-negative whole number of Kenyan shillings.");
            return;
        }

        try
        {
            var result = App.WarehouseInventory.Receive(new ReceiveWarehouseStockRequest(
                _manager.UserId,
                _selectedProduct.ProductId,
                quantity,
                supplier.Name,
                SupplierReferenceBox.Text,
                unitCost));
            ListStatusText.Text =
                $"Received {quantity} {result.ProductName} into the warehouse. Warehouse stock: " +
                $"{result.PreviousWarehouseQuantity} → {result.NewWarehouseQuantity}.";
            RefreshProducts(result.ProductId);
            ReceiptQuantityBox.Clear();
            SupplierReferenceBox.Clear();
            RefreshHistory();
        }
        catch (ArgumentException exception)
        {
            ShowError(exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            ShowError(exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            ShowError(exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            ShowError(exception.Message);
        }
        catch (OverflowException)
        {
            ShowError("The received quantity would exceed the supported warehouse stock amount.");
        }
        catch (SqliteException exception)
        {
            ShowError($"Could not save the warehouse receipt: {exception.Message}");
        }
    }

    private void TransferToStore_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct is null)
        {
            ShowError("Select a tracked product first.");
            return;
        }

        if (!int.TryParse(
                TransferQuantityBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var quantity)
            || quantity <= 0)
        {
            ShowError("Transfer quantity must be a whole number greater than zero.");
            return;
        }

        try
        {
            var result = App.WarehouseInventory.TransferToMainStore(new TransferWarehouseStockRequest(
                _manager.UserId,
                _selectedProduct.ProductId,
                quantity,
                TransferReferenceBox.Text));
            ListStatusText.Text =
                $"Transferred {quantity} {result.ProductName} to Main Store. " +
                $"Warehouse: {result.PreviousWarehouseQuantity} → {result.NewWarehouseQuantity}; " +
                $"Main Store: {result.PreviousMainStoreQuantity} → {result.NewMainStoreQuantity}.";
            RefreshProducts(result.ProductId);
            TransferQuantityBox.Clear();
            TransferReferenceBox.Clear();
            RefreshHistory();
        }
        catch (ArgumentException exception)
        {
            ShowError(exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            ShowError(exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            ShowError(exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            ShowError(exception.Message);
        }
        catch (OverflowException)
        {
            ShowError("The transfer would exceed the supported Main Store stock amount.");
        }
        catch (SqliteException exception)
        {
            ShowError($"Could not save the warehouse transfer: {exception.Message}");
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshProducts(_selectedProduct?.ProductId);

    private void RefreshHistory_Click(object sender, RoutedEventArgs e) => RefreshHistory();

    private void RefreshProducts(Guid? selectProductId = null)
    {
        try
        {
            var products = App.WarehouseInventory.FindProducts(SearchBox.Text);
            ProductsGrid.ItemsSource = products;
            ListStatusText.Foreground = (System.Windows.Media.Brush)FindResource("MutedText");
            if (selectProductId is Guid productId)
            {
                ProductsGrid.SelectedItem =
                    products.FirstOrDefault(product => product.ProductId == productId);
            }

            ListStatusText.Text = $"{products.Count} tracked product(s) shown.";
        }
        catch (SqliteException exception)
        {
            ProductsGrid.ItemsSource = null;
            ListStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
            ListStatusText.Text = $"Could not load warehouse stock: {exception.Message}";
        }
    }

    private void RefreshHistory()
    {
        try
        {
            var movements = App.WarehouseInventory.GetRecentMovements();
            MovementsGrid.ItemsSource = movements.Select(movement => movement with
            {
                MovementType = movement.MovementType switch
                {
                    "supplier_receipt" => "Received into warehouse",
                    "transfer_to_store" => "Transferred to Main Store",
                    "supplier_return" => "Returned to supplier",
                    _ => movement.MovementType
                }
            }).ToList();
            HistoryStatusText.Text = $"{movements.Count} recent warehouse movement(s).";
        }
        catch (SqliteException exception)
        {
            MovementsGrid.ItemsSource = null;
            HistoryStatusText.Text = $"Could not load warehouse history: {exception.Message}";
        }
    }

    private void ShowError(string message)
    {
        ListStatusText.Text = message;
        ListStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
    }
}
