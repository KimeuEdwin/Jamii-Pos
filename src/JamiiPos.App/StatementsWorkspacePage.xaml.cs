using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.App.Printing;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class StatementsWorkspacePage : UserControl
{
    private readonly PosUser _manager;
    private AccountStatementSnapshot? _customerStatement;
    private AccountStatementSnapshot? _supplierStatement;
    private ProductStatementSnapshot? _productStatement;

    public StatementsWorkspacePage(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        if (manager.Role != PosUserRole.Manager || App.IsCentralClient)
        {
            throw new UnauthorizedAccessException("Statements are available to a manager on the server computer.");
        }

        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        CustomerFromDatePicker.SelectedDate = monthStart;
        SupplierFromDatePicker.SelectedDate = monthStart;
        ProductFromDatePicker.SelectedDate = monthStart;
        CustomerToDatePicker.SelectedDate = today;
        SupplierToDatePicker.SelectedDate = today;
        ProductToDatePicker.SelectedDate = today;
        RefreshCustomers();
        RefreshSuppliers();
        RefreshProducts();
    }

    private void GenerateCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (CustomerBox.SelectedItem is not CustomerRecord customer)
        {
            CustomerStatementStatusText.Text = "Select a customer first.";
            return;
        }

        if (!TryReadRange(CustomerFromDatePicker, CustomerToDatePicker, out var from, out var to))
        {
            CustomerStatementStatusText.Text = "Choose a valid date range.";
            return;
        }

        try
        {
            _customerStatement = App.FinancialStatements.GetCustomerStatement(customer.CustomerId, from, to);
            CustomerEntriesGrid.ItemsSource = _customerStatement.Entries;
            CustomerStatementTotalText.Text =
                $"Opening {FormatKes(_customerStatement.OpeningBalanceKes)}   "
                + $"Closing {FormatKes(_customerStatement.ClosingBalanceKes)}";
            CustomerStatementStatusText.Text =
                $"{_customerStatement.Entries.Count} entry/entries for {customer.Name}, "
                + $"{from:dd MMM yyyy} to {to:dd MMM yyyy}.";
        }
        catch (ArgumentException exception)
        {
            ShowCustomerStatementError(exception.Message);
        }
        catch (InvalidDataException exception)
        {
            ShowCustomerStatementError(exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            ShowCustomerStatementError(exception.Message);
        }
        catch (OverflowException exception)
        {
            ShowCustomerStatementError(exception.Message);
        }
        catch (SqliteException exception)
        {
            ShowCustomerStatementError($"Could not generate customer statement: {exception.Message}");
        }
    }

    private void PrintCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (_customerStatement is null)
        {
            CustomerStatementStatusText.Text = "Generate a customer statement first.";
            return;
        }

        try
        {
            if (StatementPrinter.PrintAccountStatement(
                _customerStatement,
                "Customer",
                App.ShopSettings.GetSettings()))
            {
                CustomerStatementStatusText.Text = "Customer statement sent to the selected printer.";
            }
        }
        catch (InvalidOperationException exception)
        {
            CustomerStatementStatusText.Text = exception.Message;
        }
    }

    private void AddCustomer_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox();
        var phoneBox = new TextBox();
        var addressBox = new TextBox
        {
            AcceptsReturn = true,
            Height = 62,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        var errorText = new TextBlock
        {
            Foreground = (System.Windows.Media.Brush)FindResource("JamiiRed"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8)
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        AddField(panel, "Customer name", nameBox);
        AddField(panel, "Phone number", phoneBox);
        AddField(panel, "Address (optional)", addressBox);
        panel.Children.Add(errorText);
        var dialog = new Window
        {
            Title = "Add customer",
            Owner = Window.GetWindow(this),
            Width = 430,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.White
        };
        var save = new Button
        {
            Content = "Save customer",
            IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)FindResource("PrimaryButtonStyle")
        };
        save.Click += (_, _) =>
        {
            try
            {
                var customer = App.Customers.Save(
                    _manager.UserId,
                    null,
                    nameBox.Text,
                    phoneBox.Text,
                    addressBox.Text);
                RefreshCustomers(customer.CustomerId);
                dialog.DialogResult = true;
            }
            catch (ArgumentException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (InvalidOperationException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (UnauthorizedAccessException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (SqliteException exception)
            {
                errorText.Text = $"Could not save customer: {exception.Message}";
            }
        };
        panel.Children.Add(save);
        dialog.Content = panel;
        if (dialog.ShowDialog() == true)
        {
            CustomerStatementStatusText.Text = "Customer added to the directory.";
        }
    }

    private void GenerateSupplier_Click(object sender, RoutedEventArgs e)
    {
        if (SupplierBox.SelectedItem is not SupplierAccountSnapshot supplier)
        {
            SupplierStatementStatusText.Text = "Select a supplier first.";
            return;
        }

        if (!TryReadRange(SupplierFromDatePicker, SupplierToDatePicker, out var from, out var to))
        {
            SupplierStatementStatusText.Text = "Choose a valid date range.";
            return;
        }

        try
        {
            _supplierStatement = App.FinancialStatements.GetSupplierStatement(supplier.SupplierId, from, to);
            SupplierEntriesGrid.ItemsSource = _supplierStatement.Entries;
            SupplierStatementTotalText.Text =
                $"Opening {FormatKes(_supplierStatement.OpeningBalanceKes)}   "
                + $"Closing {FormatKes(_supplierStatement.ClosingBalanceKes)}";
            SupplierStatementStatusText.Text =
                $"{_supplierStatement.Entries.Count} entry/entries for {supplier.SupplierName}, "
                + $"{from:dd MMM yyyy} to {to:dd MMM yyyy}.";
        }
        catch (ArgumentException exception)
        {
            ShowSupplierStatementError(exception.Message);
        }
        catch (InvalidDataException exception)
        {
            ShowSupplierStatementError(exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            ShowSupplierStatementError(exception.Message);
        }
        catch (OverflowException exception)
        {
            ShowSupplierStatementError(exception.Message);
        }
        catch (SqliteException exception)
        {
            ShowSupplierStatementError($"Could not generate supplier statement: {exception.Message}");
        }
    }

    private void PrintSupplier_Click(object sender, RoutedEventArgs e)
    {
        if (_supplierStatement is null)
        {
            SupplierStatementStatusText.Text = "Generate a supplier statement first.";
            return;
        }

        try
        {
            if (StatementPrinter.PrintAccountStatement(
                _supplierStatement,
                "Supplier",
                App.ShopSettings.GetSettings()))
            {
                SupplierStatementStatusText.Text = "Supplier statement sent to the selected printer.";
            }
        }
        catch (InvalidOperationException exception)
        {
            SupplierStatementStatusText.Text = exception.Message;
        }
    }

    private void GenerateProduct_Click(object sender, RoutedEventArgs e)
    {
        if (ProductBox.SelectedItem is not CatalogProduct product)
        {
            ProductStatementStatusText.Text = "Select a product first.";
            return;
        }

        if (!TryReadRange(ProductFromDatePicker, ProductToDatePicker, out var from, out var to))
        {
            ProductStatementStatusText.Text = "Choose a valid date range.";
            return;
        }

        try
        {
            _productStatement = App.FinancialStatements.GetProductStatement(product.ProductId, from, to);
            ProductEntriesGrid.ItemsSource = _productStatement.Entries;
            ProductStatementTotalText.Text =
                $"Opening Store {_productStatement.OpeningMainStoreQuantity:N0} / Warehouse {_productStatement.OpeningWarehouseQuantity:N0}   "
                + $"Closing Store {_productStatement.ClosingMainStoreQuantity:N0} / Warehouse {_productStatement.ClosingWarehouseQuantity:N0}";
            ProductStatementStatusText.Text = product.TracksStock
                ? $"{_productStatement.Entries.Count} movement(s) for {product.Name}, "
                    + $"{from:dd MMM yyyy} to {to:dd MMM yyyy}."
                : $"{product.Name} is a service without stock tracking.";
        }
        catch (ArgumentException exception)
        {
            ShowProductStatementError(exception.Message);
        }
        catch (InvalidDataException exception)
        {
            ShowProductStatementError(exception.Message);
        }
        catch (KeyNotFoundException exception)
        {
            ShowProductStatementError(exception.Message);
        }
        catch (OverflowException exception)
        {
            ShowProductStatementError(exception.Message);
        }
        catch (SqliteException exception)
        {
            ShowProductStatementError($"Could not generate product statement: {exception.Message}");
        }
    }

    private void PrintProduct_Click(object sender, RoutedEventArgs e)
    {
        if (_productStatement is null)
        {
            ProductStatementStatusText.Text = "Generate a product statement first.";
            return;
        }

        try
        {
            if (StatementPrinter.PrintProductStatement(
                _productStatement,
                App.ShopSettings.GetSettings()))
            {
                ProductStatementStatusText.Text = "Product statement sent to the selected printer.";
            }
        }
        catch (InvalidOperationException exception)
        {
            ProductStatementStatusText.Text = exception.Message;
        }
    }

    private void RefreshCustomers(Guid? selectedCustomerId = null)
    {
        try
        {
            var customers = App.Customers.Find();
            CustomerBox.ItemsSource = customers;
            CustomerBox.SelectedItem = customers.FirstOrDefault(customer =>
                customer.CustomerId == selectedCustomerId)
                ?? customers.FirstOrDefault();
        }
        catch (SqliteException exception)
        {
            CustomerBox.ItemsSource = null;
            CustomerStatementStatusText.Text = $"Could not load customers: {exception.Message}";
        }
    }

    private void RefreshSuppliers()
    {
        try
        {
            var suppliers = App.SupplierAccounting.FindAccounts();
            SupplierBox.ItemsSource = suppliers;
            SupplierBox.SelectedItem = suppliers.FirstOrDefault();
        }
        catch (SqliteException exception)
        {
            SupplierBox.ItemsSource = null;
            SupplierStatementStatusText.Text = $"Could not load suppliers: {exception.Message}";
        }
    }

    private void RefreshProducts()
    {
        try
        {
            var products = App.ProductCatalog.FindProducts(limit: 1000);
            ProductBox.ItemsSource = products;
            ProductBox.SelectedItem = products.FirstOrDefault();
        }
        catch (ArgumentOutOfRangeException exception)
        {
            ProductStatementStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ProductBox.ItemsSource = null;
            ProductStatementStatusText.Text = $"Could not load products: {exception.Message}";
        }
    }

    private void ShowCustomerStatementError(string message)
    {
        _customerStatement = null;
        CustomerEntriesGrid.ItemsSource = null;
        CustomerStatementTotalText.Text = string.Empty;
        CustomerStatementStatusText.Text = message;
    }

    private void ShowSupplierStatementError(string message)
    {
        _supplierStatement = null;
        SupplierEntriesGrid.ItemsSource = null;
        SupplierStatementTotalText.Text = string.Empty;
        SupplierStatementStatusText.Text = message;
    }

    private void ShowProductStatementError(string message)
    {
        _productStatement = null;
        ProductEntriesGrid.ItemsSource = null;
        ProductStatementTotalText.Text = string.Empty;
        ProductStatementStatusText.Text = message;
    }

    private static bool TryReadRange(
        DatePicker fromPicker,
        DatePicker toPicker,
        out DateOnly fromDate,
        out DateOnly toDate)
    {
        fromDate = default;
        toDate = default;
        if (fromPicker.SelectedDate is not DateTime from
            || toPicker.SelectedDate is not DateTime to)
        {
            return false;
        }

        fromDate = DateOnly.FromDateTime(from);
        toDate = DateOnly.FromDateTime(to);
        return toDate >= fromDate && toDate < DateOnly.MaxValue;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 7, 0, 4)
        });
        control.Margin = new Thickness(0, 0, 0, 4);
        panel.Children.Add(control);
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
