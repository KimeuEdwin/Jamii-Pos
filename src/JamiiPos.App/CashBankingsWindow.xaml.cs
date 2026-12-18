using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class CashBankingsWindow : Window
{
    private readonly PosUser _manager;

    public CashBankingsWindow(PosUser manager, DateOnly bankingDate)
    {
        InitializeComponent();
        _manager = manager;
        BankingDatePicker.SelectedDate = bankingDate.ToDateTime(TimeOnly.MinValue);
        RefreshBankings();
    }

    private void BankingDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshBankings();
        }
    }

    private void RecordBanking_Click(object sender, RoutedEventArgs e)
    {
        if (_manager.Role != PosUserRole.Manager || App.IsCentralClient)
        {
            StatusText.Text = "Only a manager on the server computer can record bankings.";
            return;
        }

        var datePicker = new DatePicker
        {
            SelectedDate = BankingDatePicker.SelectedDate ?? DateTime.Today
        };
        var accountPicker = new ComboBox
        {
            ItemsSource = App.CashBankings.FindAccounts(),
            DisplayMemberPath = nameof(BankAccountRecord.AccountName),
            MinWidth = 250,
            SelectedIndex = 0
        };
        var amountBox = new TextBox();
        var referenceBox = new TextBox();
        var notesBox = new TextBox
        {
            AcceptsReturn = true,
            Height = 68,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        var content = new StackPanel { Margin = new Thickness(22) };
        AddField(content, "Banking date", datePicker);
        AddField(content, "Bank / account", accountPicker);
        AddField(content, "Amount deposited (KES)", amountBox);
        AddField(content, "Deposit slip / reference (optional)", referenceBox);
        AddField(content, "Notes (optional)", notesBox);
        var errorText = new TextBlock
        {
            Foreground = (Brush)FindResource("JamiiRed"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 8)
        };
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
        var dialog = new Window
        {
            Title = "Record bank deposit",
            Owner = this,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };
        var saveButton = new Button
        {
            Content = "Save banking",
            IsDefault = true,
            Style = (Style)FindResource("PrimaryButtonStyle")
        };
        CashBankingSnapshot? saved = null;
        saveButton.Click += (_, _) =>
        {
            if (datePicker.SelectedDate is not DateTime bankingDate
                || !long.TryParse(
                    amountBox.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var amountKes)
                || amountKes <= 0)
            {
                errorText.Text = datePicker.SelectedDate is null
                    ? "Choose the banking date."
                    : "Enter a positive whole number of shillings.";
                return;
            }

            if (accountPicker.SelectedItem is not BankAccountRecord account)
            {
                errorText.Text = "Add and select an active bank/account first.";
                return;
            }

            if (MessageBox.Show(
                    dialog,
                    $"Record a deposit of {FormatKes(amountKes)} to {account.AccountName}? "
                    + "This is a reference-only record: it does not change expected till cash or track a bank balance.",
                    "Confirm banking",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                saved = App.CashBankings.Record(new CreateCashBankingRequest(
                    _manager.UserId,
                    DateOnly.FromDateTime(bankingDate),
                    account.AccountName,
                    amountKes,
                    referenceBox.Text,
                    notesBox.Text,
                    account.BankAccountId));
                dialog.DialogResult = true;
            }
            catch (ArgumentException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (UnauthorizedAccessException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (InvalidOperationException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (InvalidDataException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (SqliteException exception)
            {
                errorText.Text = $"Could not save the banking: {exception.Message}";
            }
        };
        buttons.Children.Add(saveButton);
        content.Children.Add(buttons);
        dialog.Content = content;

        if (dialog.ShowDialog() == true && saved is not null)
        {
            BankingDatePicker.SelectedDate = saved.BankingDate.ToDateTime(TimeOnly.MinValue);
            RefreshBankings();
            StatusText.Text = $"Banking {saved.BankingNumber} recorded.";
        }
    }

    private void ManageAccounts_Click(object sender, RoutedEventArgs e)
    {
        if (_manager.Role != PosUserRole.Manager || App.IsCentralClient)
        {
            StatusText.Text = "Only a manager on the server computer can manage bank accounts.";
            return;
        }

        new ManageBankAccountsWindow(_manager) { Owner = this }.ShowDialog();
    }

    private void RefreshBankings()
    {
        if (BankingDatePicker.SelectedDate is not DateTime date)
        {
            return;
        }

        try
        {
            var bankings = App.CashBankings.Find(DateOnly.FromDateTime(date));
            BankingsGrid.ItemsSource = bankings;
            var total = bankings.Aggregate(0L, (sum, banking) => checked(sum + banking.AmountKes));
            TotalBankedText.Text = $"Total recorded: {FormatKes(total)}";
            StatusText.Text = $"{bankings.Count} banking record(s) for {date:dd MMM yyyy}.";
        }
        catch (ArgumentException exception)
        {
            BankingsGrid.ItemsSource = null;
            TotalBankedText.Text = string.Empty;
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            BankingsGrid.ItemsSource = null;
            TotalBankedText.Text = string.Empty;
            StatusText.Text = exception.Message;
        }
        catch (OverflowException exception)
        {
            BankingsGrid.ItemsSource = null;
            TotalBankedText.Text = string.Empty;
            StatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            BankingsGrid.ItemsSource = null;
            TotalBankedText.Text = string.Empty;
            StatusText.Text = $"Could not load banking records: {exception.Message}";
        }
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
