using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class StockReceivingWindow : Window
{
    private readonly PosUser _manager;
    private CatalogProduct? _selectedProduct;

    public StockReceivingWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        SupplierBox.ItemsSource = App.Suppliers.FindSuppliers();
        RefreshProducts();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProducts();

    private void ProductsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedProduct = ProductsGrid.SelectedItem as CatalogProduct;
        if (_selectedProduct is null)
        {
            SelectedProductText.Text = "Select a product from the list";
            CurrentStockText.Text = string.Empty;
            return;
        }

        SelectedProductText.Text = $"{_selectedProduct.Name} · {_selectedProduct.Category}";
        CurrentStockText.Text = _selectedProduct.TracksStock
            ? $"Current quantity: {_selectedProduct.StockQuantity}"
            : "This service does not track stock and cannot receive inventory.";
        SupplierBox.SelectedItem = SupplierBox.Items
            .OfType<SupplierRecord>()
            .FirstOrDefault(supplier =>
                string.Equals(supplier.Name, _selectedProduct.SupplierName, StringComparison.OrdinalIgnoreCase));
        UnitCostBox.Text = _selectedProduct.PurchasePriceKes.ToString(CultureInfo.InvariantCulture);
        ErrorText.Text = string.Empty;
    }

    private void SaveReceipt_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (_selectedProduct is null)
        {
            ErrorText.Text = "Select a product first.";
            return;
        }

        if (!_selectedProduct.TracksStock)
        {
            ErrorText.Text = "This service does not track stock.";
            return;
        }

        if (SupplierBox.SelectedItem is not SupplierRecord supplier)
        {
            ErrorText.Text = "Choose a supplier. Add new suppliers in Suppliers & orders.";
            return;
        }

        if (!int.TryParse(QuantityBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            ErrorText.Text = "Quantity received must be a whole number greater than zero.";
            return;
        }

        if (!long.TryParse(UnitCostBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var unitCost)
            || unitCost < 0)
        {
            ErrorText.Text = "Unit buying cost must be a non-negative whole number of Kenyan shillings.";
            return;
        }

        try
        {
            var result = App.StockReceiving.Receive(new ReceiveStockRequest(
                _manager.UserId,
                _selectedProduct.ProductId,
                quantity,
                supplier.Name,
                ReferenceBox.Text,
                unitCost));
            ListStatusText.Text =
                $"Received {quantity} {result.ProductName}. Stock: {result.PreviousStock} → {result.NewStock}.";
            RefreshProducts(result.ProductId);
            QuantityBox.Clear();
            ReferenceBox.Clear();
            QuantityBox.Focus();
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
        catch (OverflowException)
        {
            ErrorText.Text = "The received quantity would exceed the supported stock amount.";
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not save the stock receipt: {exception.Message}";
        }
    }

    private void RefreshProducts(Guid? selectProductId = null)
    {
        try
        {
            var products = App.ProductCatalog.FindProducts(SearchBox.Text);
            ProductsGrid.ItemsSource = products;
            if (selectProductId is Guid productId)
            {
                ProductsGrid.SelectedItem = products.FirstOrDefault(product => product.ProductId == productId);
            }

            ListStatusText.Text = $"{products.Count} products shown.";
        }
        catch (SqliteException exception)
        {
            ProductsGrid.ItemsSource = null;
            ListStatusText.Text = $"Could not load products: {exception.Message}";
        }
    }
}
