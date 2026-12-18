using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class DailyReportWindow : UserControl
{
    private readonly PosUser _manager;
    private DailySalesReport? _report;

    public DailyReportWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        BusinessDatePicker.SelectedDate = DateTime.Today;
        RefreshReport();
    }

    private void BusinessDatePicker_SelectedDateChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        RefreshReport();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshReport();

    private void Bankings_Click(object sender, RoutedEventArgs e)
    {
        if (App.IsCentralClient)
        {
            StatusText.Text = "Bankings are managed by a manager on the server computer.";
            return;
        }

        var bankingDate = BusinessDatePicker.SelectedDate ?? DateTime.Today;
        new CashBankingsWindow(_manager, DateOnly.FromDateTime(bankingDate))
        {
            Owner = Window.GetWindow(this)
        }.ShowDialog();
    }

    private void CashInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_report is null)
        {
            RefreshReport();
            return;
        }

        UpdateCashDifference();
    }

    private void CloseDay_Click(object sender, RoutedEventArgs e)
    {
        CloseErrorText.Text = string.Empty;
        if (BusinessDatePicker.SelectedDate is not DateTime businessDate)
        {
            CloseErrorText.Text = "Choose a business date.";
            return;
        }

        if (!long.TryParse(
                OpeningFloatBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var openingFloat)
            || openingFloat < 0)
        {
            CloseErrorText.Text = "Opening float must be a non-negative whole number.";
            return;
        }

        if (!long.TryParse(
                CountedCashBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var countedCash)
            || countedCash < 0)
        {
            CloseErrorText.Text = "Counted cash must be a non-negative whole number.";
            return;
        }

        try
        {
            var closing = App.DailyReport.CloseDay(
                _manager.UserId,
                businessDate,
                openingFloat,
                countedCash);
            RefreshReport();
            CloseStatusText.Text =
                $"Closed as {FormatKes(closing.ExpectedCashKes)} expected, "
                + $"{FormatKes(closing.CountedCashKes)} counted, "
                + $"difference {FormatKes(closing.DifferenceKes)}.";
            StatusText.Text = $"Cash close recorded for {closing.BusinessDate}.";
        }
        catch (ArgumentException exception)
        {
            CloseErrorText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            CloseErrorText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            CloseErrorText.Text = exception.Message;
        }
        catch (InvalidDataException exception)
        {
            CloseErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            CloseErrorText.Text = $"Could not save the cash close: {exception.Message}";
        }
    }

    private void RefreshReport()
    {
        if (BusinessDatePicker.SelectedDate is not DateTime businessDate)
        {
            return;
        }

        var openingFloat = long.TryParse(
            OpeningFloatBox?.Text,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var parsedOpeningFloat)
            && parsedOpeningFloat >= 0
                ? parsedOpeningFloat
                : 0;

        try
        {
            _report = App.DailyReport.GetReportWithOpeningFloat(businessDate, openingFloat);
            var report = _report;
            if (report is null)
            {
                return;
            }

            GrossSalesText.Text = FormatKes(report.GrossSalesKes);
            LineDiscountText.Text = FormatKes(report.LineDiscountKes);
            SaleDiscountText.Text = FormatKes(report.SaleDiscountKes);
            CustomerCreditNotesText.Text = FormatKes(report.CustomerCreditNotesKes);
            CustomerDebitNotesText.Text = FormatKes(report.CustomerDebitNotesKes);
            NetSalesText.Text = FormatKes(report.NetSalesKes);
            SaleCountText.Text = report.SaleCount.ToString(CultureInfo.InvariantCulture);
            CategoryGrid.ItemsSource = report.SalesByCategory;
            TopItemsGrid.ItemsSource = report.TopSellingItems;
            UpdateCashDifference();

            var closing = report.Closing;
            if (closing is not null)
            {
                if (OpeningFloatBox is not null)
                {
                    OpeningFloatBox.Text = closing.OpeningFloatKes.ToString(CultureInfo.InvariantCulture);
                }

                if (CountedCashBox is not null)
                {
                    CountedCashBox.Text = closing.CountedCashKes.ToString(CultureInfo.InvariantCulture);
                }

                if (ExpectedCashText is not null)
                {
                    ExpectedCashText.Text = FormatKes(closing.ExpectedCashKes);
                }

                if (DifferenceText is not null)
                {
                    DifferenceText.Text = FormatKes(closing.DifferenceKes);
                }

                CloseStatusText.Text =
                    $"Already closed by {closing.ClosedByName} "
                    + $"at {closing.ClosedUtc.ToLocalTime():dd MMM yyyy HH:mm}.";
                CloseDayButton.IsEnabled = false;
            }
            else
            {
                CloseStatusText.Text = "Not yet closed.";
                CloseDayButton.IsEnabled = true;
                CountedCashBox.Text = string.IsNullOrWhiteSpace(CountedCashBox.Text)
                    ? "0"
                    : CountedCashBox.Text;
            }

            StatusText.Text = $"{report.SaleCount} sale(s) on {report.BusinessDate}.";
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            CloseDayButton.IsEnabled = false;
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Could not load the report: {exception.Message}";
            CloseDayButton.IsEnabled = false;
        }
    }

    private void UpdateCashDifference()
    {
        if (_report is null)
        {
            return;
        }

        var openingFloat = long.TryParse(
            OpeningFloatBox?.Text,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var parsedOpening)
            && parsedOpening >= 0
                ? parsedOpening
                : 0;

        try
        {
            var report = _report;
            if (report is null)
            {
                return;
            }

            if (report.Closing is null)
            {
                if (BusinessDatePicker.SelectedDate is not DateTime selectedDate)
                {
                    return;
                }

                var preview = App.DailyReport.GetReportWithOpeningFloat(
                    selectedDate,
                    openingFloat);
                ExpectedCashText.Text = FormatKes(preview.CashExpectedKes);
                _report = preview;
                report = preview;
            }

            var counted = long.TryParse(
                CountedCashBox?.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsedCounted)
                && parsedCounted >= 0
                    ? parsedCounted
                    : 0;
            var expected = report.CashExpectedKes;
            DifferenceText.Text = FormatKes(counted - expected);
        }
        catch (ArgumentException)
        {
            DifferenceText.Text = "KES 0";
        }
        catch (InvalidOperationException exception)
        {
            DifferenceText.Text = exception.Message;
        }
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
