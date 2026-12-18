using System.Windows;
using System.Windows.Input;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App;

public partial class ServerConnectionWindow : Window
{
    public ServerConnectionWindow(string initialAddress)
    {
        InitializeComponent();
        ServerAddressBox.Text = initialAddress;
    }

    public CentralPosClient? ConnectedClient { get; private set; }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectionErrorText.Text = string.Empty;
        if (!Uri.TryCreate(ServerAddressBox.Text.Trim(), UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback))
        {
            ConnectionErrorText.Text =
                "Enter a valid HTTPS server address. HTTP is allowed only for a server on this same computer during setup.";
            return;
        }

        var client = new CentralPosClient(address);
        try
        {
            if (!client.CheckHealth())
            {
                client.Dispose();
                ConnectionErrorText.Text = "The POS server did not respond. Check the address and server status.";
                return;
            }

            ConnectedClient = client;
            DialogResult = true;
        }
        catch (CentralServerUnavailableException exception)
        {
            client.Dispose();
            ConnectionErrorText.Text = exception.Message;
        }
        catch (ArgumentException exception)
        {
            client.Dispose();
            ConnectionErrorText.Text = exception.Message;
        }
    }

    private void ServerAddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Connect_Click(sender, e);
            e.Handled = true;
        }
    }
}
