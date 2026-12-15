using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class ProductCatalogWindow : UserControl
{
    public ProductCatalogWindow()
    {
        InitializeComponent();
        RefreshProducts();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProducts();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ProductsGrid.Items.Count > 0)
        {
            ProductsGrid.SelectedIndex = 0;
            EditSelectedProduct();
            e.Handled = true;
        }
    }

    private void AddProduct_Click(object sender, RoutedEventArgs e) => OpenEditor(null);

    private void EditProduct_Click(object sender, RoutedEventArgs e) => EditSelectedProduct();

    private void ProductsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditSelectedProduct();

    private void EditSelectedProduct()
    {
        if (ProductsGrid.SelectedItem is CatalogProduct product)
        {
            OpenEditor(product);
        }
        else
        {
            SetStatus("Select a product to edit.");
        }
    }

    private void OpenEditor(CatalogProduct? product)
    {
        var editor = new ProductEditorWindow(product) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() == true)
        {
            RefreshProducts();
            SetStatus(product is null ? "Product added." : "Product updated.");
        }
    }

    private void RefreshProducts()
    {
        try
        {
            ProductsGrid.ItemsSource = App.ProductCatalog.FindProducts(SearchBox.Text);
            SetStatus($"{ProductsGrid.Items.Count} products shown. Double-click a row or choose Edit selected.");
        }
        catch (SqliteException exception)
        {
            ProductsGrid.ItemsSource = null;
            SetStatus($"Could not load products: {exception.Message}");
        }
    }

    private void SetStatus(string message) => StatusText.Text = message;
}
