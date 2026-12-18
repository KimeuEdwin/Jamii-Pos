using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class SupplierReturnEditorWindow : Window
{
    private readonly PosUser _manager;
    private readonly ObservableCollection<ReturnDraftLine> _lines = [];

    public SupplierReturnEditorWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        LinesGrid.ItemsSource = _lines;

        try
        {
            SupplierBox.ItemsSource = App.Suppliers.FindSuppliers();
            ProductBox.ItemsSource = App.WarehouseInventory.FindProducts()
                .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not load suppliers or warehouse stock: {exception.Message}";
        }
    }

    public SupplierReturnSnapshot? SavedReturn { get; private set; }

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
            ErrorText.Text = "Choose a tracked warehouse product.";
            return;
        }

        if (!int.TryParse(QuantityBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            ErrorText.Text = "Return quantity must be a whole number greater than zero.";
            return;
        }

        if (!long.TryParse(UnitCostBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var unitCost)
            || unitCost < 0)
        {
            ErrorText.Text = "Unit value must be a non-negative whole number of Kenyan shillings.";
            return;
        }

        if (_lines.Any(line => line.Product.ProductId == product.ProductId))
        {
            ErrorText.Text = "This product is already on the note. Remove it first if you need to change its quantity.";
            return;
        }

        if (quantity > product.WarehouseQuantity)
        {
            ErrorText.Text =
                $"Only {product.WarehouseQuantity} unit(s) are currently in Warehouse. "
                + "A draft may also fail to post if stock changes before posting.";
            return;
        }

        try
        {
            _lines.Add(new ReturnDraftLine(product, quantity, unitCost));
            UpdateTotal();
            QuantityBox.Clear();
            ProductBox.Focus();
        }
        catch (OverflowException)
        {
            ErrorText.Text = "The return line value exceeds the supported amount.";
        }
    }

    private void RemoveLine_Click(object sender, RoutedEventArgs e)
    {
        if (LinesGrid.SelectedItem is not ReturnDraftLine line)
        {
            ErrorText.Text = "Select a return line to remove.";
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
            ErrorText.Text = "Add at least one product to the return note.";
            return;
        }

        try
        {
            SavedReturn = App.SupplierPurchasing.CreateSupplierReturn(new CreateSupplierReturnRequest(
                _manager.UserId,
                supplier.SupplierId,
                ReasonBox.Text,
                ReferenceBox.Text,
                NotesBox.Text,
                _lines.Select(line => new SupplierReturnLineRequest(
                    line.Product.ProductId,
                    line.Quantity)).ToArray()));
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
            ErrorText.Text = $"Could not save the goods return note: {exception.Message}";
        }
    }

    private void UpdateTotal()
    {
        var total = _lines.Aggregate(0L, (sum, line) => checked(sum + line.TotalKes));
        TotalText.Text = $"Estimated returned value: KES {total.ToString("N0", CultureInfo.InvariantCulture)}";
    }

    private sealed record ReturnDraftLine(WarehouseProduct Product, int Quantity, long UnitCostKes)
    {
        public long TotalKes => checked((long)Quantity * UnitCostKes);
    }
}
