using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class CustomerPickerWindow : Window
{
    public CustomerPickerWindow()
    {
        InitializeComponent();
        RefreshCustomers();
    }

    public CustomerRecord? SelectedCustomer { get; private set; }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshCustomers();
        }
    }

    private void SelectCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (CustomersGrid.SelectedItem is not CustomerRecord customer)
        {
            StatusText.Text = "Select a customer first.";
            return;
        }

        SelectedCustomer = customer;
        DialogResult = true;
    }

    private void CustomersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CustomersGrid.SelectedItem is CustomerRecord)
        {
            SelectCustomer_Click(sender, e);
        }
    }

    private void RefreshCustomers()
    {
        try
        {
            var customers = App.FindCustomers(SearchBox.Text);
            CustomersGrid.ItemsSource = customers;
            StatusText.Text = $"{customers.Count} customer(s). New invoice customers are added to this list when saved.";
        }
        catch (InvalidOperationException exception)
        {
            CustomersGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            CustomersGrid.ItemsSource = null;
            StatusText.Text = $"Could not load customers: {exception.Message}";
        }
    }
}
