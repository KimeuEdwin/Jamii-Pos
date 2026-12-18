using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using JamiiPos.App.Printing;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class SupplierWorkspacePage : UserControl
{
    private readonly PosUser _manager;
    private SupplierRecord? _selectedSupplier;

    public SupplierWorkspacePage(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        RefreshSuppliers();
        RefreshPurchaseOrders();
        RefreshSupplierReturns();
    }

    private void SupplierSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshSuppliers();

    private void RefreshSuppliers_Click(object sender, RoutedEventArgs e) => RefreshSuppliers();

    private void SuppliersGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedSupplier = SuppliersGrid.SelectedItem as SupplierRecord;
        if (_selectedSupplier is null)
        {
            return;
        }

        SupplierFormTitleText.Text = "Edit supplier";
        SupplierNameBox.Text = _selectedSupplier.Name;
        SupplierContactBox.Text = _selectedSupplier.ContactName ?? string.Empty;
        SupplierPhoneBox.Text = _selectedSupplier.Phone ?? string.Empty;
        SupplierEmailBox.Text = _selectedSupplier.Email ?? string.Empty;
        SupplierAddressBox.Text = _selectedSupplier.Address ?? string.Empty;
        SupplierNotesBox.Text = _selectedSupplier.Notes ?? string.Empty;
        SupplierErrorText.Text = string.Empty;
    }

    private void ClearSupplier_Click(object sender, RoutedEventArgs e) => ClearSupplierForm();

    private void SaveSupplier_Click(object sender, RoutedEventArgs e)
    {
        SupplierErrorText.Text = string.Empty;
        try
        {
            var saved = App.Suppliers.Save(new SaveSupplierRequest(
                _manager.UserId,
                _selectedSupplier?.SupplierId,
                SupplierNameBox.Text,
                SupplierContactBox.Text,
                SupplierPhoneBox.Text,
                SupplierEmailBox.Text,
                SupplierAddressBox.Text,
                SupplierNotesBox.Text));
            RefreshSuppliers(saved.SupplierId);
            SupplierListStatusText.Text = $"Supplier {saved.Name} saved.";
        }
        catch (ArgumentException exception)
        {
            SupplierErrorText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            SupplierErrorText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            SupplierErrorText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            SupplierErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            SupplierErrorText.Text = $"Could not save supplier: {exception.Message}";
        }
    }

    private void OrderSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshPurchaseOrders();
        }
    }

    private void OrderStatusFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshPurchaseOrders();
        }
    }

    private void NewPurchaseOrder_Click(object sender, RoutedEventArgs e) =>
        OpenPurchaseOrderEditor(null);

    private void EditPurchaseOrder_Click(object sender, RoutedEventArgs e)
    {
        if (PurchaseOrdersGrid.SelectedItem is not PurchaseOrderSnapshot { Status: "draft" } order)
        {
            OrderStatusText.Text = "Select a draft order to edit.";
            return;
        }

        OpenPurchaseOrderEditor(order);
    }

    private void MarkPurchaseOrderOrdered_Click(object sender, RoutedEventArgs e)
    {
        if (PurchaseOrdersGrid.SelectedItem is not PurchaseOrderSnapshot order)
        {
            OrderStatusText.Text = "Select a purchase order first.";
            return;
        }

        try
        {
            var updated = App.SupplierPurchasing.MarkPurchaseOrderOrdered(_manager.UserId, order.PurchaseOrderId);
            RefreshPurchaseOrders(updated.PurchaseOrderId);
            OrderStatusText.Text = $"{updated.OrderNumber} marked as ordered.";
        }
        catch (ArgumentException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            OrderStatusText.Text = $"Could not update the order: {exception.Message}";
        }
    }

    private void ReceivePurchaseOrder_Click(object sender, RoutedEventArgs e)
    {
        if (PurchaseOrdersGrid.SelectedItem is not PurchaseOrderSnapshot order)
        {
            OrderStatusText.Text = "Select an ordered purchase order first.";
            return;
        }

        if (order.Status is not ("ordered" or "partially_received"))
        {
            OrderStatusText.Text = "Only ordered purchase orders with outstanding items can be received.";
            return;
        }

        var dialog = new ReceivePurchaseOrderWindow(_manager, order)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.Receipt is not PurchaseOrderReceiptResult receipt)
        {
            return;
        }

        RefreshPurchaseOrders(order.PurchaseOrderId);
        RefreshSupplierReturns();
        OrderStatusText.Text =
            $"Receipt {receipt.ReceiptNumber} saved. {receipt.OrderNumber} is {FormatStatus(receipt.Status)}; "
            + "received quantities were added to Warehouse.";
    }

    private void PrintPurchaseOrder_Click(object sender, RoutedEventArgs e) => PrintSelectedPurchaseOrder();

    private void PurchaseOrdersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        PrintSelectedPurchaseOrder();

    private void CancelPurchaseOrder_Click(object sender, RoutedEventArgs e)
    {
        if (PurchaseOrdersGrid.SelectedItem is not PurchaseOrderSnapshot order)
        {
            OrderStatusText.Text = "Select a purchase order first.";
            return;
        }

        if (MessageBox.Show(
                Window.GetWindow(this),
                $"Cancel {order.OrderNumber}? Any quantities already received will remain in Warehouse.",
                "Cancel purchase order",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var cancelled = App.SupplierPurchasing.CancelPurchaseOrder(_manager.UserId, order.PurchaseOrderId);
            RefreshPurchaseOrders(cancelled.PurchaseOrderId);
            OrderStatusText.Text = $"{cancelled.OrderNumber} cancelled.";
        }
        catch (ArgumentException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            OrderStatusText.Text = $"Could not cancel the order: {exception.Message}";
        }
    }

    private void ReturnSearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        RefreshSupplierReturns();

    private void NewSupplierReturn_Click(object sender, RoutedEventArgs e) => OpenSupplierReturnEditor();

    private void PostSupplierReturn_Click(object sender, RoutedEventArgs e)
    {
        if (SupplierReturnsGrid.SelectedItem is not SupplierReturnSnapshot { Status: "draft" } note)
        {
            ReturnStatusText.Text = "Select a draft goods return note to post.";
            return;
        }

        if (MessageBox.Show(
                Window.GetWindow(this),
                $"Post {note.ReturnNumber} and deduct its quantities from Warehouse? "
                + "Do this only after the goods have physically left the warehouse. Posting cannot be undone.",
                "Post goods return note",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var posted = App.SupplierPurchasing.PostSupplierReturn(_manager.UserId, note.SupplierReturnId);
            RefreshSupplierReturns(posted.SupplierReturnId);
            ReturnStatusText.Text =
                $"{posted.ReturnNumber} posted. Warehouse stock has been reduced; "
                + "supplier credit is handled outside the POS.";
        }
        catch (ArgumentException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (OverflowException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ReturnStatusText.Text = $"Could not post the return note: {exception.Message}";
        }
    }

    private void PrintSupplierReturn_Click(object sender, RoutedEventArgs e) => PrintSelectedSupplierReturn();

    private void SupplierReturnsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        PrintSelectedSupplierReturn();

    private void CancelSupplierReturn_Click(object sender, RoutedEventArgs e)
    {
        if (SupplierReturnsGrid.SelectedItem is not SupplierReturnSnapshot { Status: "draft" } note)
        {
            ReturnStatusText.Text = "Select a draft goods return note to cancel.";
            return;
        }

        if (MessageBox.Show(
                Window.GetWindow(this),
                $"Cancel draft {note.ReturnNumber}? It will remain in the audit history.",
                "Cancel return note",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var cancelled = App.SupplierPurchasing.CancelSupplierReturn(_manager.UserId, note.SupplierReturnId);
            RefreshSupplierReturns(cancelled.SupplierReturnId);
            ReturnStatusText.Text = $"{cancelled.ReturnNumber} cancelled.";
        }
        catch (ArgumentException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ReturnStatusText.Text = $"Could not cancel the return note: {exception.Message}";
        }
    }

    private void ClearSupplierForm()
    {
        _selectedSupplier = null;
        SuppliersGrid.SelectedItem = null;
        SupplierFormTitleText.Text = "Add supplier";
        SupplierNameBox.Clear();
        SupplierContactBox.Clear();
        SupplierPhoneBox.Clear();
        SupplierEmailBox.Clear();
        SupplierAddressBox.Clear();
        SupplierNotesBox.Clear();
        SupplierErrorText.Text = string.Empty;
        SupplierNameBox.Focus();
    }

    private void OpenPurchaseOrderEditor(PurchaseOrderSnapshot? order)
    {
        var dialog = new PurchaseOrderEditorWindow(_manager, order)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.SavedOrder is not PurchaseOrderSnapshot saved)
        {
            return;
        }

        RefreshPurchaseOrders(saved.PurchaseOrderId);
        OrderStatusText.Text = $"Draft purchase order {saved.OrderNumber} saved.";
        if (MessageBox.Show(
                Window.GetWindow(this),
                $"Purchase order {saved.OrderNumber} is saved as a draft. Print it now?",
                "Purchase order saved",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            PrintPurchaseOrder(saved);
        }
    }

    private void OpenSupplierReturnEditor()
    {
        var dialog = new SupplierReturnEditorWindow(_manager)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.SavedReturn is not SupplierReturnSnapshot saved)
        {
            return;
        }

        RefreshSupplierReturns(saved.SupplierReturnId);
        ReturnStatusText.Text = $"Draft goods return note {saved.ReturnNumber} saved.";
        if (MessageBox.Show(
                Window.GetWindow(this),
                $"Return note {saved.ReturnNumber} is saved as a draft. Print it now?",
                "Return note saved",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            PrintSupplierReturn(saved);
        }
    }

    private void PrintSelectedPurchaseOrder()
    {
        if (PurchaseOrdersGrid.SelectedItem is not PurchaseOrderSnapshot order)
        {
            OrderStatusText.Text = "Select a purchase order to print.";
            return;
        }

        PrintPurchaseOrder(order);
    }

    private void PrintPurchaseOrder(PurchaseOrderSnapshot order)
    {
        try
        {
            if (SupplierDocumentPrinter.PrintPurchaseOrder(order, App.ShopSettings.GetSettings()))
            {
                OrderStatusText.Text = $"Purchase order {order.OrderNumber} sent to the selected printer.";
            }
        }
        catch (InvalidOperationException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (ArgumentException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
    }

    private void PrintSelectedSupplierReturn()
    {
        if (SupplierReturnsGrid.SelectedItem is not SupplierReturnSnapshot note)
        {
            ReturnStatusText.Text = "Select a goods return note to print.";
            return;
        }

        PrintSupplierReturn(note);
    }

    private void PrintSupplierReturn(SupplierReturnSnapshot note)
    {
        try
        {
            if (SupplierDocumentPrinter.PrintSupplierReturn(note, App.ShopSettings.GetSettings()))
            {
                ReturnStatusText.Text = $"Goods return note {note.ReturnNumber} sent to the selected printer.";
            }
        }
        catch (InvalidOperationException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (ArgumentException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
    }

    private void RefreshSuppliers(Guid? selectedSupplierId = null)
    {
        try
        {
            var suppliers = App.Suppliers.FindSuppliers(SupplierSearchBox.Text);
            SuppliersGrid.ItemsSource = suppliers;
            if (selectedSupplierId is Guid supplierId)
            {
                SuppliersGrid.SelectedItem =
                    suppliers.FirstOrDefault(supplier => supplier.SupplierId == supplierId);
            }

            SupplierListStatusText.Text = $"{suppliers.Count} supplier(s). Select a row to edit.";
        }
        catch (SqliteException exception)
        {
            SuppliersGrid.ItemsSource = null;
            SupplierListStatusText.Text = $"Could not load suppliers: {exception.Message}";
        }
    }

    private void RefreshPurchaseOrders(Guid? selectedOrderId = null)
    {
        var status = (OrderStatusFilterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(status))
        {
            status = null;
        }

        try
        {
            var orders = App.SupplierPurchasing.FindPurchaseOrders(OrderSearchBox.Text, status);
            PurchaseOrdersGrid.ItemsSource = orders;
            if (selectedOrderId is Guid orderId)
            {
                PurchaseOrdersGrid.SelectedItem =
                    orders.FirstOrDefault(order => order.PurchaseOrderId == orderId);
            }

            OrderStatusText.Text = $"{orders.Count} purchase order(s). New orders start as drafts.";
        }
        catch (ArgumentException exception)
        {
            OrderStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            PurchaseOrdersGrid.ItemsSource = null;
            OrderStatusText.Text = $"Could not load purchase orders: {exception.Message}";
        }
    }

    private void RefreshSupplierReturns(Guid? selectedReturnId = null)
    {
        try
        {
            var notes = App.SupplierPurchasing.FindSupplierReturns(ReturnSearchBox.Text);
            SupplierReturnsGrid.ItemsSource = notes;
            if (selectedReturnId is Guid returnId)
            {
                SupplierReturnsGrid.SelectedItem =
                    notes.FirstOrDefault(note => note.SupplierReturnId == returnId);
            }

            ReturnStatusText.Text = $"{notes.Count} goods return note(s). Draft notes do not change stock.";
        }
        catch (ArgumentException exception)
        {
            ReturnStatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            SupplierReturnsGrid.ItemsSource = null;
            ReturnStatusText.Text = $"Could not load goods return notes: {exception.Message}";
        }
    }

    private static string FormatStatus(string status) => status switch
    {
        "partially_received" => "partially received",
        "received" => "fully received",
        _ => status
    };
}
