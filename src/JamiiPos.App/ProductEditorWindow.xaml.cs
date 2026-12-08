using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class ProductEditorWindow : Window
{
    private readonly CatalogProduct? _product;

    public ProductEditorWindow(CatalogProduct? product)
    {
        InitializeComponent();
        _product = product;
        CategoryBox.ItemsSource = new[]
        {
            new CategoryOption("books", "Books"),
            new CategoryOption("stationery", "Stationery"),
            new CategoryOption("paper", "Paper"),
            new CategoryOption("services", "Services")
        };
        CategoryBox.DisplayMemberPath = nameof(CategoryOption.Label);
        CategoryBox.SelectedValuePath = nameof(CategoryOption.Value);
        CategoryBox.SelectedValue = product?.Category ?? "stationery";

        if (product is null)
        {
            Title = "Add product";
            HeadingText.Text = "Add product";
            TracksStockBox.IsChecked = true;
            OpeningStockBox.Text = "0";
            ReorderLevelBox.Text = "0";
            StockNoteText.Text = "Opening stock is recorded in stock history. Later stock changes use the stock-receiving and adjustment tools.";
        }
        else
        {
            Title = "Edit product";
            HeadingText.Text = "Edit product";
            NameBox.Text = product.Name;
            BarcodeBox.Text = product.Barcode ?? string.Empty;
            PurchasePriceBox.Text = product.PurchasePriceKes.ToString(CultureInfo.InvariantCulture);
            SellingPriceBox.Text = product.SellingPriceKes.ToString(CultureInfo.InvariantCulture);
            SupplierBox.Text = product.SupplierName ?? string.Empty;
            ReorderLevelBox.Text = product.ReorderLevel.ToString(CultureInfo.InvariantCulture);
            TracksStockBox.IsChecked = product.TracksStock;
            OpeningStockPanel.Visibility = Visibility.Collapsed;
            StockNoteText.Text = $"Current stock: {product.StockQuantity}. Stock is not edited here; use a recorded receipt or adjustment so stock history remains accurate.";
        }

        UpdateStockControls();
    }

    private void TracksStockBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateStockControls();
    }

    private void UpdateStockControls()
    {
        if (OpeningStockBox is null || TracksStockBox is null)
        {
            return;
        }

        OpeningStockBox.IsEnabled = _product is null && TracksStockBox.IsChecked == true;
        if (!OpeningStockBox.IsEnabled && _product is null)
        {
            OpeningStockBox.Text = "0";
        }
    }

    private void SaveProduct_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (CategoryBox.SelectedValue is not string category)
        {
            ErrorText.Text = "Choose a product category.";
            return;
        }

        if (!TryReadNonNegativeLong(PurchasePriceBox.Text, "Buying price", out var purchasePrice)
            || !TryReadNonNegativeLong(SellingPriceBox.Text, "Selling price", out var sellingPrice)
            || !TryReadNonNegativeInt(ReorderLevelBox.Text, "Reorder level", out var reorderLevel))
        {
            return;
        }

        int? openingStock = null;
        if (_product is null)
        {
            if (!TryReadNonNegativeInt(OpeningStockBox.Text, "Opening stock", out var parsedOpeningStock))
            {
                return;
            }

            openingStock = parsedOpeningStock;
        }

        var tracksStock = TracksStockBox.IsChecked == true;
        if (!tracksStock && openingStock > 0)
        {
            ErrorText.Text = "A product without stock tracking must have zero opening stock.";
            return;
        }

        try
        {
            App.ProductCatalog.SaveProduct(new SaveProductRequest(
                _product?.ProductId,
                NameBox.Text,
                category,
                BarcodeBox.Text,
                purchasePrice,
                sellingPrice,
                reorderLevel,
                tracksStock,
                SupplierBox.Text,
                openingStock));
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
        catch (KeyNotFoundException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = exception.SqliteErrorCode == 19
                ? "That barcode/ISBN is already assigned, or one of the values is not valid."
                : $"Could not save product: {exception.Message}";
        }
    }

    private bool TryReadNonNegativeLong(string text, string field, out long value)
    {
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 0)
        {
            return true;
        }

        ErrorText.Text = $"{field} must be a non-negative whole number of Kenyan shillings.";
        return false;
    }

    private bool TryReadNonNegativeInt(string text, string field, out int value)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 0)
        {
            return true;
        }

        ErrorText.Text = $"{field} must be a non-negative whole number.";
        return false;
    }

    private sealed record CategoryOption(string Value, string Label);
}
