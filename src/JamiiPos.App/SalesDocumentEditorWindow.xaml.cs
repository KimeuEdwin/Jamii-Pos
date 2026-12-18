using System.IO;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JamiiPos.Domain.Calculations;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class SalesDocumentEditorWindow : Window
{
    private readonly PosUser _user;
    private readonly SalesDocumentType _type;
    private readonly ObservableCollection<CartLineViewModel> _lines = [];
    private Guid? _selectedCustomerId;
    private bool _isApplyingCustomerSelection;

    public SalesDocumentEditorWindow(PosUser user, SalesDocumentType type)
    {
        InitializeComponent();
        _user = user;
        _type = type;
        DataContext = this;
        Lines = _lines;
        _lines.CollectionChanged += Lines_CollectionChanged;

        var typeLabel = FormatType(type);
        DocumentTypeText.Text = $"New {typeLabel}";
        Title = $"Create {typeLabel}";
        var isInvoice = type == SalesDocumentType.Invoice;
        InvoicePaymentPanel.Visibility = isInvoice ? Visibility.Visible : Visibility.Collapsed;
        DueDatePicker.Visibility = isInvoice ? Visibility.Visible : Visibility.Collapsed;
    }

    public ObservableCollection<CartLineViewModel> Lines { get; }
    public SalesDocumentSnapshot? SavedDocument { get; private set; }

    private void SelectCustomer_Click(object sender, RoutedEventArgs e)
    {
        var picker = new CustomerPickerWindow { Owner = this };
        if (picker.ShowDialog() != true || picker.SelectedCustomer is not CustomerRecord customer)
        {
            return;
        }

        _isApplyingCustomerSelection = true;
        CustomerNameBox.Text = customer.Name;
        CustomerPhoneBox.Text = customer.Phone;
        CustomerAddressBox.Text = customer.Address ?? string.Empty;
        _selectedCustomerId = customer.CustomerId;
        _isApplyingCustomerSelection = false;
        ErrorText.Text = string.Empty;
    }

    private void CustomerDetails_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isApplyingCustomerSelection)
        {
            _selectedCustomerId = null;
        }
    }

    private void ProductSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        ProductResultsList.ItemsSource = string.IsNullOrWhiteSpace(ProductSearchBox.Text)
            ? null
            : SearchProducts(ProductSearchBox.Text.Trim());
        if (ProductResultsList.Items.Count > 0)
        {
            ProductResultsList.SelectedIndex = 0;
        }
    }

    private void ProductSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(ProductSearchBox.Text))
        {
            return;
        }

        var query = ProductSearchBox.Text.Trim();
        var products = SearchProducts(query);
        var exactBarcode = products.FirstOrDefault(product =>
            string.Equals(product.Barcode, query, StringComparison.OrdinalIgnoreCase));
        if (exactBarcode is not null)
        {
            AddProduct(exactBarcode);
            ProductSearchBox.Clear();
        }
        else
        {
            ProductResultsList.ItemsSource = products;
            if (ProductResultsList.Items.Count > 0)
            {
                ProductResultsList.SelectedIndex = 0;
            }
        }

        e.Handled = true;
    }

    private void AddSelectedProduct_Click(object sender, RoutedEventArgs e)
    {
        if (ProductResultsList.SelectedItem is ProductLookupResult product)
        {
            AddProduct(product);
        }
        else
        {
            ErrorText.Text = "Select a product from the search results first.";
        }
    }

    private void IncreaseQuantity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line })
        {
            if (_type == SalesDocumentType.Invoice
                && line.Product.TracksStock
                && line.Quantity >= line.Product.StockQuantity)
            {
                ErrorText.Text = $"Only {line.Product.StockQuantity} {line.Name} currently in stock.";
                return;
            }

            line.Quantity++;
            ErrorText.Text = string.Empty;
        }
    }

    private void DecreaseQuantity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line } && line.Quantity > 1)
        {
            line.Quantity--;
            ErrorText.Text = string.Empty;
        }
    }

    private void RemoveLine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line })
        {
            _lines.Remove(line);
            ErrorText.Text = string.Empty;
        }
    }

    private void SaleDiscountBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void InitialPaymentBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateTotals();

    private void Lines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (CartLineViewModel line in e.OldItems)
            {
                line.PropertyChanged -= Line_PropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (CartLineViewModel line in e.NewItems)
            {
                line.PropertyChanged += Line_PropertyChanged;
            }
        }

        UpdateTotals();
    }

    private void Line_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateTotals();

    private void SaveDocument_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (!TryReadTotals(out var totals))
        {
            return;
        }

        if (_type == SalesDocumentType.Invoice && totals.TotalKes <= 0)
        {
            ErrorText.Text = "A final invoice total must be greater than zero.";
            return;
        }

        if (!long.TryParse(
                InitialPaymentBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var initialPayment)
            || initialPayment < 0
            || initialPayment > totals.TotalKes)
        {
            ErrorText.Text = "Initial payment must be a whole-shilling amount between zero and the total.";
            return;
        }

        if (_type != SalesDocumentType.Invoice && initialPayment != 0)
        {
            ErrorText.Text = "Only a final invoice can receive a payment.";
            return;
        }

        Guid? managerId = null;
        string? managerPin = null;
        long threshold;
        try
        {
            threshold = App.Store.GetManagerDiscountThresholdKes();
        }
        catch (InvalidDataException exception)
        {
            ErrorText.Text = exception.Message;
            return;
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not read the discount setting: {exception.Message}";
            return;
        }
        catch (InvalidOperationException exception)
        {
            ErrorText.Text = exception.Message;
            return;
        }

        if (checked(totals.LineDiscountKes + totals.SaleDiscountKes) > threshold)
        {
            if (!TryPromptManager(out var manager, out managerPin))
            {
                ErrorText.Text = "Manager approval was cancelled.";
                return;
            }

            managerId = manager.UserId;
        }

        try
        {
            SavedDocument = App.SalesDocuments.Create(new CreateSalesDocumentRequest(
                _user.UserId,
                _type,
                CustomerNameBox.Text,
                CustomerPhoneBox.Text,
                CustomerAddressBox.Text,
                DueDatePicker.SelectedDate is DateTime dueDate
                    ? DateOnly.FromDateTime(dueDate)
                    : null,
                null,
                _lines.Select(line => new SalesDocumentLineRequest(
                    line.Product.ProductId,
                    line.Quantity,
                    ParseDiscount(line))).ToList(),
                totals.SaleDiscountKes,
                initialPayment,
                initialPayment > 0
                    ? ((ComboBoxItem)PaymentMethodBox.SelectedItem).Content.ToString()
                    : null,
                managerId,
                managerPin,
                CustomerId: _selectedCustomerId));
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
        catch (InvalidDataException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (OverflowException)
        {
            ErrorText.Text = "The document amount is too large.";
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not save the document: {exception.Message}";
        }
    }

    private void AddProduct(ProductLookupResult product)
    {
        var existing = _lines.FirstOrDefault(line => line.Product.ProductId == product.ProductId);
        if (existing is not null)
        {
            if (_type == SalesDocumentType.Invoice
                && product.TracksStock
                && existing.Quantity >= product.StockQuantity)
            {
                ErrorText.Text = $"Only {product.StockQuantity} {product.Name} currently in stock.";
                return;
            }

            existing.Quantity++;
        }
        else
        {
            if (_type == SalesDocumentType.Invoice
                && product.TracksStock
                && product.StockQuantity == 0)
            {
                ErrorText.Text = $"{product.Name} is out of stock.";
                return;
            }

            _lines.Add(new CartLineViewModel(product));
        }

        ErrorText.Text = string.Empty;
        ProductSearchBox.Clear();
        ProductSearchBox.Focus();
    }

    private IReadOnlyList<ProductLookupResult> SearchProducts(string query)
    {
        try
        {
            return App.Store.SearchProducts(query);
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Product search failed: {exception.Message}";
            return [];
        }
        catch (InvalidOperationException exception)
        {
            ErrorText.Text = exception.Message;
            return [];
        }
    }

    private void UpdateTotals()
    {
        if (!IsLoaded)
        {
            return;
        }

        try
        {
            var totals = CalculateTotals();
            TotalText.Text = $"Total: {FormatKes(totals.TotalKes)}";
            ErrorText.Text = string.Empty;
        }
        catch (ArgumentException exception)
        {
            TotalText.Text = "Total: —";
            ErrorText.Text = exception.Message;
        }
        catch (OverflowException)
        {
            TotalText.Text = "Total: —";
            ErrorText.Text = "The document amount is too large.";
        }
    }

    private bool TryReadTotals(out SaleTotals totals)
    {
        try
        {
            totals = CalculateTotals();
            return true;
        }
        catch (ArgumentException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (OverflowException)
        {
            ErrorText.Text = "The document amount is too large.";
        }

        totals = new SaleTotals(0, 0, 0, 0);
        return false;
    }

    private SaleTotals CalculateTotals()
    {
        if (_lines.Count == 0)
        {
            throw new ArgumentException("Add at least one product to the document.");
        }

        foreach (var line in _lines)
        {
            if (!line.TryGetDiscount(out var discount))
            {
                throw new ArgumentException($"Enter a whole-shilling discount for {line.Name}.");
            }

            var lineSubtotal = checked((long)line.Quantity * line.UnitPriceKes);
            if (line.Quantity <= 0 || discount < 0 || discount > lineSubtotal)
            {
                throw new ArgumentException($"The quantity or discount for {line.Name} is invalid.");
            }
        }

        if (!long.TryParse(
                SaleDiscountBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var saleDiscount))
        {
            throw new ArgumentException("Sale discount must be a whole number of shillings.");
        }

        return SaleCalculator.Calculate(
            _lines.Select(line => new SaleLineInput(
                line.Quantity,
                line.UnitPriceKes,
                ParseDiscount(line))),
            saleDiscount);
    }

    private static long ParseDiscount(CartLineViewModel line)
    {
        if (!line.TryGetDiscount(out var discountKes))
        {
            throw new ArgumentException($"Enter a whole-shilling discount for {line.Name}.");
        }

        return discountKes;
    }

    private bool TryPromptManager(out PosUser manager, out string pin)
    {
        var nameBox = new TextBox();
        var pinBox = new PasswordBox();
        var errorText = new TextBlock
        {
            Foreground = (Brush)FindResource("JamiiRed"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 8)
        };
        var dialog = new Window
        {
            Title = "Manager approval",
            Owner = this,
            Width = 390,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("PageBackground")
        };
        var content = new StackPanel { Margin = new Thickness(22) };
        content.Children.Add(new TextBlock
        {
            Text = "This discount is above the cashier limit. Enter a manager name and PIN.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });
        AddField(content, "Manager name", nameBox);
        AddField(content, "Manager PIN", pinBox);
        content.Children.Add(errorText);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(new Button
        {
            Content = "Cancel",
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0)
        });
        var approve = new Button
        {
            Content = "Approve",
            IsDefault = true,
            Style = (Style)FindResource("PrimaryButtonStyle")
        };
        PosUser? authenticatedManager = null;
        approve.Click += (_, _) =>
        {
            try
            {
                authenticatedManager = App.Store.VerifyCredentials(nameBox.Text, pinBox.Password);
                if (authenticatedManager?.Role != PosUserRole.Manager)
                {
                    authenticatedManager = null;
                    errorText.Text = "The name or PIN is not an active manager account.";
                    return;
                }

                dialog.DialogResult = true;
            }
            catch (ArgumentException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (SqliteException exception)
            {
                errorText.Text = $"Could not check the manager account: {exception.Message}";
            }
            catch (InvalidOperationException exception)
            {
                errorText.Text = exception.Message;
            }
        };
        buttons.Children.Add(approve);
        content.Children.Add(buttons);
        dialog.Content = new Border
        {
            Padding = new Thickness(2),
            Child = content,
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10)
        };

        var accepted = dialog.ShowDialog() == true && authenticatedManager is not null;
        manager = authenticatedManager!;
        pin = pinBox.Password;
        return accepted;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Margin = new Thickness(0, 8, 0, 4)
        });
        panel.Children.Add(control);
    }

    private static string FormatType(SalesDocumentType type) => type switch
    {
        SalesDocumentType.Quotation => "quotation",
        SalesDocumentType.ProformaInvoice => "proforma invoice",
        SalesDocumentType.Invoice => "final invoice",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
