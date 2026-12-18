using System.Windows;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class ManageBankAccountsWindow : Window
{
    private readonly PosUser _manager;

    public ManageBankAccountsWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        RefreshAccounts();
    }

    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var account = App.CashBankings.CreateAccount(_manager.UserId, NewAccountNameBox.Text);
            NewAccountNameBox.Clear();
            RefreshAccounts(account.BankAccountId);
            StatusText.Text = $"{account.AccountName} added.";
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Could not add the bank account: {exception.Message}";
        }
    }

    private void ToggleAccount_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsGrid.SelectedItem is not BankAccountRecord account)
        {
            StatusText.Text = "Select a bank account first.";
            return;
        }

        var newStatus = !account.IsActive;
        if (account.IsActive
            && MessageBox.Show(
                this,
                $"Deactivate {account.AccountName}? Existing banking records will be kept.",
                "Confirm account deactivation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            App.CashBankings.SetAccountActive(_manager.UserId, account.BankAccountId, newStatus);
            RefreshAccounts(account.BankAccountId);
            StatusText.Text = newStatus
                ? $"{account.AccountName} activated."
                : $"{account.AccountName} deactivated.";
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            StatusText.Text = exception.Message;
            RefreshAccounts();
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Could not update the bank account: {exception.Message}";
        }
    }

    private void AccountsGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (AccountsGrid.SelectedItem is BankAccountRecord account)
        {
            ToggleAccountButton.Content = account.IsActive ? "Deactivate selected" : "Activate selected";
        }
    }

    private void RefreshAccounts(Guid? selectedAccountId = null)
    {
        try
        {
            var accounts = App.CashBankings.FindAccounts(includeInactive: true);
            AccountsGrid.ItemsSource = accounts;
            AccountsGrid.SelectedItem = accounts.FirstOrDefault(account =>
                account.BankAccountId == selectedAccountId)
                ?? accounts.FirstOrDefault();
        }
        catch (SqliteException exception)
        {
            AccountsGrid.ItemsSource = null;
            StatusText.Text = $"Could not load bank accounts: {exception.Message}";
        }
    }
}
