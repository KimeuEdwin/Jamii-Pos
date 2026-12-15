using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class StockControlWindow : UserControl
{
    private readonly PosUser _manager;
    private CatalogProduct? _selectedProduct;

    public StockControlWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        ReasonTypeBox.ItemsSource = new[]
        {
            new ReasonOption(StockAdjustmentType.Damaged, "Damaged"),
            new ReasonOption(StockAdjustmentType.Lost, "Lost"),
            new ReasonOption(StockAdjustmentType.StockCountCorrection, "Stock count correction"),
            new ReasonOption(StockAdjustmentType.Other, "Other")
        };
        ReasonTypeBox.DisplayMemberPath = nameof(ReasonOption.Label);
        ReasonTypeBox.SelectedValuePath = nameof(ReasonOption.Type);
        ReasonTypeBox.SelectedValue = StockAdjustmentType.Damaged;
        RefreshLowStock();
        RefreshProducts();
    }

    private void RefreshLowStock_Click(object sender, RoutedEventArgs e) => RefreshLowStock();

    private void AdjustLowStock_Click(object sender, RoutedEventArgs e)
    {
        if (LowStockGrid.SelectedItem is not CatalogProduct product)
        {
            LowStockStatusText.Text = "Select a low-stock product first.";
            return;
        }

        ControlTabs.SelectedIndex = 1;
        ProductSearchBox.Text = product.Name;
        ProductsGrid.SelectedItem = ProductsGrid.Items
            .OfType<CatalogProduct>()
            .FirstOrDefault(candidate => candidate.ProductId == product.ProductId);
        QuantityDeltaBox.Focus();
    }

    private void ProductSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProducts();

    private void ProductsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedProduct = ProductsGrid.SelectedItem as CatalogProduct;
        if (_selectedProduct is null)
        {
            SelectedProductText.Text = "Select a product";
            CurrentStockText.Text = string.Empty;
            return;
        }

        SelectedProductText.Text = $"{_selectedProduct.Name} · {_selectedProduct.Category}";
        CurrentStockText.Text = $"Current quantity: {_selectedProduct.StockQuantity}";
        AdjustmentErrorText.Text = string.Empty;
    }

    private void ReasonTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QuantityHelpText is null || ReasonTypeBox.SelectedValue is not StockAdjustmentType type)
        {
            return;
        }

        QuantityHelpText.Text = type switch
        {
            StockAdjustmentType.Damaged => "Enter a negative quantity, for example -2, to remove damaged items.",
            StockAdjustmentType.Lost => "Enter a negative quantity, for example -1, to record missing items.",
            StockAdjustmentType.StockCountCorrection => "Enter the difference from the current quantity. Use + to add or - to reduce stock.",
            StockAdjustmentType.Other => "Enter a signed quantity change. Use + to add or - to reduce stock.",
            _ => string.Empty
        };
    }

    private void SaveAdjustment_Click(object sender, RoutedEventArgs e)
    {
        AdjustmentErrorText.Text = string.Empty;
        if (_selectedProduct is null)
        {
            AdjustmentErrorText.Text = "Select a product first.";
            return;
        }

        if (!int.TryParse(
                QuantityDeltaBox.Text,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var quantityDelta)
            || quantityDelta == 0)
        {
            AdjustmentErrorText.Text = "Quantity change must be a non-zero whole number; use - to reduce stock.";
            return;
        }

        if (ReasonTypeBox.SelectedValue is not StockAdjustmentType type)
        {
            AdjustmentErrorText.Text = "Choose a reason category.";
            return;
        }

        try
        {
            var result = App.StockAdjustment.Adjust(new AdjustStockRequest(
                _manager.UserId,
                _selectedProduct.ProductId,
                quantityDelta,
                type,
                ReasonBox.Text));

            ProductListStatusText.Text =
                $"{result.ProductName}: {result.PreviousStock} → {result.NewStock} ({FormatQuantity(result.QuantityDelta)}).";
            QuantityDeltaBox.Clear();
            ReasonBox.Clear();
            RefreshProducts(result.ProductId);
            RefreshLowStock();
        }
        catch (ArgumentException exception)
        {
            AdjustmentErrorText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            AdjustmentErrorText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            AdjustmentErrorText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            AdjustmentErrorText.Text = exception.Message;
        }
        catch (OverflowException)
        {
            AdjustmentErrorText.Text = "The adjusted quantity would exceed the supported stock amount.";
        }
        catch (SqliteException exception)
        {
            AdjustmentErrorText.Text = $"Could not save the stock adjustment: {exception.Message}";
        }
    }

    private void RefreshProducts(Guid? selectProductId = null)
    {
        try
        {
            var products = App.ProductCatalog
                .FindProducts(ProductSearchBox.Text)
                .Where(product => product.TracksStock)
                .ToList();
            ProductsGrid.ItemsSource = products;
            TrackedProductCountText.Text = products.Count.ToString(CultureInfo.InvariantCulture);
            if (selectProductId is Guid productId)
            {
                ProductsGrid.SelectedItem =
                    products.FirstOrDefault(product => product.ProductId == productId);
            }

            ProductListStatusText.Text = $"{products.Count} tracked products shown.";
        }
        catch (SqliteException exception)
        {
            ProductsGrid.ItemsSource = null;
            TrackedProductCountText.Text = "—";
            ProductListStatusText.Text = $"Could not load products: {exception.Message}";
        }
    }

    private void RefreshLowStock()
    {
        try
        {
            var products = App.ProductCatalog.FindLowStockProducts();
            LowStockGrid.ItemsSource = products;
            LowStockCountText.Text = products.Count.ToString(CultureInfo.InvariantCulture);
            LowStockStatusText.Text = products.Count == 0
                ? "No products are at or below their reorder level."
                : $"{products.Count} product(s) need attention.";
        }
        catch (SqliteException exception)
        {
            LowStockGrid.ItemsSource = null;
            LowStockCountText.Text = "—";
            LowStockStatusText.Text = $"Could not load low-stock products: {exception.Message}";
        }
    }

    private static string FormatQuantity(int quantity) =>
        quantity > 0 ? $"+{quantity}" : quantity.ToString(CultureInfo.InvariantCulture);

    private sealed record ReasonOption(StockAdjustmentType Type, string Label);
}
