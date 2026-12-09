using System.Globalization;
using System.IO;
using System.Windows;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class ShopSettingsWindow : Window
{
    private readonly PosUser _manager;

    public ShopSettingsWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        try
        {
            var settings = App.ShopSettings.GetSettings();
            ShopNameBox.Text = settings.ShopName;
            ShopAddressBox.Text = settings.ShopAddress;
            ShopPhoneBox.Text = settings.ShopPhone;
            DiscountThresholdBox.Text =
                settings.DiscountManagerThresholdKes.ToString(CultureInfo.InvariantCulture);
        }
        catch (InvalidDataException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not load shop settings: {exception.Message}";
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (!long.TryParse(
                DiscountThresholdBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var threshold)
            || threshold < 0)
        {
            ErrorText.Text = "Manager discount threshold must be a non-negative whole number.";
            return;
        }

        try
        {
            App.ShopSettings.SaveSettings(
                _manager.UserId,
                new ShopSettings(
                    ShopNameBox.Text,
                    ShopAddressBox.Text,
                    ShopPhoneBox.Text,
                    threshold));
            DialogResult = true;
        }
        catch (ArgumentException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (InvalidDataException exception)
        {
            ErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ErrorText.Text = $"Could not save shop settings: {exception.Message}";
        }
    }
}
