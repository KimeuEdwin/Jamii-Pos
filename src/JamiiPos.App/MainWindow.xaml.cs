using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JamiiPos.Domain.Calculations;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;
using JamiiPos.App.Printing;
using System.Printing;
using System.Windows.Threading;

namespace JamiiPos.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<CartLineViewModel> _cartLines = [];
    private readonly DispatcherTimer? _serverCheckTimer;
    private Guid? _pendingSaleRequestId;
    private bool _serverCheckInProgress;
    private PosUser? _currentUser;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        CartLines = _cartLines;
        _cartLines.CollectionChanged += CartLines_CollectionChanged;

        if (App.IsCentralClient)
        {
            LoginModeTitleText.Text = "CONNECTED TO CENTRAL SERVER";
            LoginModeDescriptionText.Text = "Sales are saved to the shop database on the server computer.";
            ServerConnectionTitleText.Text = "●  Central server";
            ServerConnectionDescriptionText.Text = "Sales are shared with the server computer.";
            App.RemoteClient!.SessionExpired += RemoteClient_SessionExpired;
        }

        try
        {
            if (App.Store.HasUsers())
            {
                ShowLogin();
            }
            else if (App.IsCentralClient)
            {
                ShowLogin();
                LoginErrorText.Text =
                    "Ask the manager to create the first user on the server computer.";
            }
            else
            {
                ShowManagerSetup();
            }
        }
        catch (InvalidOperationException exception)
        {
            ShowLogin();
            LoginErrorText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            ShowLogin();
            LoginErrorText.Text = $"Could not load till users: {exception.Message}";
        }

        if (App.IsCentralClient)
        {
            _serverCheckTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            _serverCheckTimer.Tick += ServerCheckTimer_Tick;
            _serverCheckTimer.Start();
            Closed += (_, _) => _serverCheckTimer.Stop();
        }
    }

    public ObservableCollection<CartLineViewModel> CartLines { get; }

    private void ShowManagerSetup()
    {
        NavigationColumn.Width = new GridLength(0);
        NavigationPanel.Visibility = Visibility.Collapsed;
        MainHeader.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        LoginPanel.Visibility = Visibility.Collapsed;
        TillPanel.Visibility = Visibility.Collapsed;
        ManagementHost.Content = null;
        ManagementHost.Visibility = Visibility.Collapsed;
        SessionBar.Visibility = Visibility.Collapsed;
        SetupNameBox.Focus();
    }

    private void ShowLogin()
    {
        NavigationColumn.Width = new GridLength(0);
        NavigationPanel.Visibility = Visibility.Collapsed;
        MainHeader.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Collapsed;
        LoginPanel.Visibility = Visibility.Visible;
        TillPanel.Visibility = Visibility.Collapsed;
        ManagementHost.Content = null;
        ManagementHost.Visibility = Visibility.Collapsed;
        SessionBar.Visibility = Visibility.Collapsed;
        StatusText.Visibility = Visibility.Collapsed;
        LoginNameBox.Clear();
        ClearLoginPin();
        LoginErrorText.Text = string.Empty;
        LoginNameBox.Focus();
    }

    private void EnterTill(PosUser user)
    {
        _currentUser = user;
        CurrentUserText.Text = $"{user.DisplayName} ({RoleName(user.Role)})";
        AddUserButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProductsButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        ReceiveStockButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        StockControlButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        WarehouseButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        SuppliersButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        DailyReportButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        StatementsButton.Visibility = user.Role == PosUserRole.Manager && !App.IsCentralClient
            ? Visibility.Visible
            : Visibility.Collapsed;
        ImportButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        BackupButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        SaleCorrectionButton.Visibility = user.Role == PosUserRole.Manager
            ? Visibility.Visible
            : Visibility.Collapsed;
        NavigationColumn.Width = new GridLength(236);
        NavigationPanel.Visibility = Visibility.Visible;
        MainHeader.Visibility = Visibility.Visible;
        SessionBar.Visibility = Visibility.Visible;
        StatusText.Visibility = Visibility.Visible;
        SetupPanel.Visibility = Visibility.Collapsed;
        LoginPanel.Visibility = Visibility.Collapsed;
        TillPanel.Visibility = Visibility.Visible;
        ManagementHost.Content = null;
        ManagementHost.Visibility = Visibility.Collapsed;
        SetPageHeader(
            "New sale",
            $"{DateTime.Today:dddd, d MMMM} · Till 01");
        SetActiveNavigation(CheckoutNavButton);
        SearchBox.Clear();
        SearchResultsList.ItemsSource = GetAllProductResults();
        SearchBox.Focus();
        LoadQuickButtons();
        UpdateTotals();
        SetStatus("Ready for sale.");
    }

    private void Checkout_Click(object sender, RoutedEventArgs e)
    {
        ManagementHost.Content = null;
        ManagementHost.Visibility = Visibility.Collapsed;
        TillPanel.Visibility = Visibility.Visible;
        SetPageHeader("New sale", $"{DateTime.Today:dddd, d MMMM} · Till 01");
        SetActiveNavigation(CheckoutNavButton);
        SearchResultsList.ItemsSource = string.IsNullOrWhiteSpace(SearchBox.Text)
            ? GetAllProductResults()
            : SearchProducts(SearchBox.Text);
        SearchBox.Focus();
    }

    private void Documents_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser is null)
        {
            SetStatus("Sign in before creating a document.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before creating a final invoice.");
            return;
        }

        new SalesDocumentsWindow(_currentUser) { Owner = this }.ShowDialog();
        RefreshProductDataViews();
    }

    private void ShowAllProducts_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchResultsList.ItemsSource = GetAllProductResults();
        SearchBox.Focus();
    }

    private void AddSearchResult_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ProductLookupResult product })
        {
            AddProduct(product);
        }
    }

    private void CreateManager_Click(object sender, RoutedEventArgs e)
    {
        var name = SetupNameBox.Text.Trim();
        var pin = SetupPinBox.Password;
        if (pin != SetupConfirmPinBox.Password)
        {
            SetStatus("The PIN entries do not match.");
            SetupConfirmPinBox.Clear();
            SetupConfirmPinBox.Focus();
            return;
        }

        try
        {
            var manager = App.Store.CreateInitialManager(name, pin);
            SetupPinBox.Clear();
            SetupConfirmPinBox.Clear();
            EnterTill(manager);
        }
        catch (ArgumentException exception)
        {
            SetStatus(exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            SetStatus(exception.Message);
        }
        catch (SqliteException exception)
        {
            SetStatus($"Could not save the manager account: {exception.Message}");
        }
    }

    private void Login_Click(object sender, RoutedEventArgs e)
    {
        LoginErrorText.Text = string.Empty;
        try
        {
            var user = App.Store.Authenticate(LoginNameBox.Text, LoginPinBox.Password);
            if (user is null)
            {
                LoginErrorText.Text = "The name or PIN is incorrect.";
                ClearLoginPin();
                LoginPinBox.Focus();
                return;
            }

            ClearLoginPin();
            EnterTill(user);
        }
        catch (ArgumentException exception)
        {
            LoginErrorText.Text = exception.Message;
            ClearLoginPin();
        }
        catch (SqliteException exception)
        {
            LoginErrorText.Text = $"Could not check the login: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            LoginErrorText.Text = exception.Message;
            ClearLoginPin();
        }
        catch (InvalidOperationException exception)
        {
            LoginErrorText.Text = exception.Message;
            ClearLoginPin();
        }
    }

    private void LoginNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        LoginNamePlaceholder.Visibility = string.IsNullOrEmpty(LoginNameBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LoginPinBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        LoginPinPlaceholder.Visibility = string.IsNullOrEmpty(LoginPinBox.Password)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (LoginPinTextBox.Text != LoginPinBox.Password)
        {
            LoginPinTextBox.Text = LoginPinBox.Password;
        }
    }

    private void LoginPinTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        LoginPinPlaceholder.Visibility = string.IsNullOrEmpty(LoginPinTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (LoginPinBox.Password != LoginPinTextBox.Text)
        {
            LoginPinBox.Password = LoginPinTextBox.Text;
        }
    }

    private void ToggleLoginPinVisibility_Click(object sender, RoutedEventArgs e)
    {
        var showPin = LoginPinTextBox.Visibility != Visibility.Visible;
        LoginPinTextBox.Visibility = showPin ? Visibility.Visible : Visibility.Collapsed;
        LoginPinBox.Visibility = showPin ? Visibility.Collapsed : Visibility.Visible;
        ToggleLoginPinButton.Content = showPin ? "Hide" : "Show";
        if (showPin)
        {
            LoginPinTextBox.Text = LoginPinBox.Password;
            LoginPinTextBox.Focus();
            LoginPinTextBox.CaretIndex = LoginPinTextBox.Text.Length;
        }
        else
        {
            LoginPinBox.Focus();
        }
    }

    private void ClearLoginPin()
    {
        LoginPinBox.Clear();
        LoginPinTextBox.Clear();
        LoginPinBox.Visibility = Visibility.Visible;
        LoginPinTextBox.Visibility = Visibility.Collapsed;
        LoginPinPlaceholder.Visibility = Visibility.Visible;
        ToggleLoginPinButton.Content = "Show";
    }

    private void LoginBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Login_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void ServerCheckTimer_Tick(object? sender, EventArgs e)
    {
        if (_serverCheckInProgress || App.RemoteClient is null)
        {
            return;
        }

        _serverCheckInProgress = true;
        try
        {
            await UpdateServerAvailabilityAsync();
        }
        finally
        {
            _serverCheckInProgress = false;
        }
    }

    private async void RetryServerConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_serverCheckInProgress)
        {
            return;
        }

        _serverCheckInProgress = true;
        try
        {
            await UpdateServerAvailabilityAsync();
        }
        finally
        {
            _serverCheckInProgress = false;
        }
    }

    private void RemoteClient_SessionExpired(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ClearSale();
            _currentUser = null;
            ShowLogin();
            LoginErrorText.Text = "Your server session ended. Sign in again to continue.";
        });
    }

    private async Task UpdateServerAvailabilityAsync()
    {
        var online = false;
        try
        {
            online = await App.RemoteClient!.CheckHealthAsync();
        }
        catch (CentralServerUnavailableException)
        {
        }

        ServerOfflineOverlay.Visibility = online
            ? Visibility.Collapsed
            : Visibility.Visible;
        PageContainer.IsEnabled = online;
        NavigationPanel.IsEnabled = online;
        MainHeader.IsEnabled = online;
    }

    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (_cartLines.Count > 0
            && MessageBox.Show(
                this,
                "The current sale has not been completed. Discard it and log out?",
                "Confirm log out",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        ClearSale();
        _currentUser = null;
        var logoutMessage = "Signed out.";
        try
        {
            App.RemoteClient?.Logout();
        }
        catch (CentralServerUnavailableException)
        {
            logoutMessage = "Signed out on this terminal. The server session will expire automatically.";
        }

        ShowLogin();
        LoginErrorText.Text = logoutMessage;
    }

    private void AddUser_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can add users.");
            return;
        }

        var nameBox = new TextBox { FontSize = 18, Padding = new Thickness(8) };
        var roleBox = new ComboBox
        {
            FontSize = 18,
            Padding = new Thickness(8),
            ItemsSource = Enum.GetValues<PosUserRole>(),
            SelectedItem = PosUserRole.Cashier
        };
        var pinBox = new PasswordBox { FontSize = 18, Padding = new Thickness(8) };
        var confirmPinBox = new PasswordBox { FontSize = 18, Padding = new Thickness(8) };
        var dialog = CreateFormDialog("Add till user", 440);
        var content = new StackPanel();
        AddField(content, "Name", nameBox);
        AddField(content, "Role", roleBox);
        AddField(content, "PIN (4–8 digits)", pinBox);
        AddField(content, "Confirm PIN", confirmPinBox);
        var errorText = new TextBlock
        {
            Foreground = Brushes.Firebrick,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 8)
        };
        content.Children.Add(errorText);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var cancelButton = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var saveButton = new Button
        {
            Content = "Create user",
            Padding = new Thickness(14, 8, 14, 8),
            Background = (Brush)FindResource("JamiiRed"),
            Foreground = Brushes.White,
            IsDefault = true
        };
        saveButton.Click += (_, _) =>
        {
            if (pinBox.Password != confirmPinBox.Password)
            {
                errorText.Text = "The PIN entries do not match.";
                confirmPinBox.Clear();
                confirmPinBox.Focus();
                return;
            }

            try
            {
                App.Store.CreateUser(
                    _currentUser!.UserId,
                    nameBox.Text,
                    pinBox.Password,
                    (PosUserRole)roleBox.SelectedItem!);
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
                errorText.Text = $"Could not save the user: {exception.Message}";
            }
        };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(saveButton);
        content.Children.Add(buttons);
        dialog.Content = new Border { Padding = new Thickness(24), Child = content };

        if (dialog.ShowDialog() == true)
        {
            SetStatus("User account created.");
        }
    }

    private void Products_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can edit the product catalogue.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before editing products.");
            return;
        }

        ShowManagementPage(
            new ProductCatalogWindow(),
            ProductsButton,
            "Product catalogue",
            "Manage products, prices and reorder levels");
    }

    private void ReceiveStock_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can receive supplier stock.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before receiving stock.");
            return;
        }

        new StockReceivingWindow(_currentUser) { Owner = this }.ShowDialog();
        RefreshProductDataViews();
    }

    private void StockControl_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can adjust inventory.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before adjusting stock.");
            return;
        }

        ShowManagementPage(
            new StockControlWindow(_currentUser),
            StockControlButton,
            "Stock control",
            "Review stock levels and recent movement");
    }

    private void Warehouse_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can manage warehouse stock.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before transferring stock.");
            return;
        }

        ShowManagementPage(
            new WarehouseControlPage(_currentUser),
            WarehouseButton,
            "Warehouse",
            "Receive stock and transfer it to Main Store");
    }

    private void Suppliers_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can manage suppliers and purchase orders.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before managing supplier documents.");
            return;
        }

        ShowManagementPage(
            new SupplierWorkspacePage(_currentUser),
            SuppliersButton,
            "Suppliers & purchasing",
            "Manage supplier contacts, purchasing documents and account balances");
    }

    private void DailyReport_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can view the daily report.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before closing or viewing the day.");
            return;
        }

        ShowManagementPage(
            new DailyReportWindow(_currentUser),
            DailyReportButton,
            "Daily report",
            $"Today · {DateTime.Today:dddd, d MMMM}");
    }

    private void Statements_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager || App.IsCentralClient)
        {
            SetStatus("Statements are available to a manager on the server computer.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before viewing statements.");
            return;
        }

        ShowManagementPage(
            new StatementsWorkspacePage(_currentUser),
            StatementsButton,
            "Statements",
            "Customer, supplier and product history");
    }

    private void ShowManagementPage(
        UserControl page,
        Button navigationButton,
        string title,
        string subtitle)
    {
        TillPanel.Visibility = Visibility.Collapsed;
        ManagementHost.Content = page;
        ManagementHost.Visibility = Visibility.Visible;
        SetPageHeader(title, subtitle);
        SetActiveNavigation(navigationButton);
    }

    private void SetPageHeader(string title, string subtitle)
    {
        PageTitleText.Text = title;
        PageSubtitleText.Text = subtitle;
    }

    private void SetActiveNavigation(Button activeButton)
    {
        Button[] navigationButtons =
        [
            CheckoutNavButton,
            ProductsButton,
            StockControlButton,
            WarehouseButton,
            SuppliersButton,
            DailyReportButton,
            StatementsButton,
            ReprintReceiptButton,
            ReceiveStockButton,
            ImportButton,
            BackupButton,
            SettingsButton,
            SaleCorrectionButton,
            AddUserButton
        ];

        foreach (var button in navigationButtons)
        {
            button.ClearValue(Button.BackgroundProperty);
            button.ClearValue(Button.ForegroundProperty);
            button.ClearValue(Control.FontWeightProperty);
        }

        activeButton.Background = (Brush)FindResource("JamiiWhite");
        activeButton.Foreground = (Brush)FindResource("JamiiGreen");
        activeButton.FontWeight = FontWeights.SemiBold;
    }

    private void ImportProducts_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can import products.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before importing products.");
            return;
        }

        new ProductImportWindow(_currentUser) { Owner = this }.ShowDialog();
        RefreshProductDataViews();
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can manage backups.");
            return;
        }

        if (_cartLines.Count > 0)
        {
            SetStatus("Complete or discard the current sale before backup or restore.");
            return;
        }

        new BackupWindow(_currentUser) { Owner = this }.ShowDialog();
        RefreshProductDataViews();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can change shop settings.");
            return;
        }

        new ShopSettingsWindow(_currentUser) { Owner = this }.ShowDialog();
    }

    private void RefreshProductDataViews()
    {
        LoadQuickButtons();

        if (TillPanel.Visibility == Visibility.Visible)
        {
            SearchResultsList.ItemsSource = string.IsNullOrWhiteSpace(SearchBox.Text)
                ? GetAllProductResults()
                : SearchProducts(SearchBox.Text);
            return;
        }

        ManagementHost.Content = ManagementHost.Content switch
        {
            ProductCatalogWindow => new ProductCatalogWindow(),
            StockControlWindow => new StockControlWindow(_currentUser!),
            DailyReportWindow => new DailyReportWindow(_currentUser!),
            _ => ManagementHost.Content
        };
    }

    private void LoadQuickButtons()
    {
        QuickButtonsPanel.Children.Clear();
        try
        {
            foreach (var product in App.ProductCatalog.FindProducts(null, 8))
            {
                var button = new Button
                {
                    Content = new TextBlock
                    {
                        Text = $"{product.Name}\n{FormatKes(product.SellingPriceKes)}",
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    },
                    Tag = product,
                    Width = 112,
                    Height = 64,
                    Margin = new Thickness(0, 0, 8, 8),
                    FontSize = 13,
                    Background = (Brush)FindResource("JamiiBlue"),
                    Foreground = Brushes.Black
                };
                button.Click += QuickButton_Click;
                QuickButtonsPanel.Children.Add(button);
            }
        }
        catch (SqliteException exception)
        {
            SetStatus($"Could not load quick buttons: {exception.Message}");
        }
    }

    private void QuickButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CatalogProduct product })
        {
            AddProduct(ToLookupResult(product));
        }
    }

    private void SaleCorrection_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser?.Role != PosUserRole.Manager)
        {
            SetStatus("Only a manager can void or return a sale.");
            return;
        }

        var receiptBox = new TextBox { FontSize = 18, Padding = new Thickness(8) };
        var reasonBox = new TextBox
        {
            FontSize = 16,
            Padding = new Thickness(8),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 70
        };
        var typeBox = new ComboBox
        {
            FontSize = 17,
            Padding = new Thickness(8),
            ItemsSource = new[]
            {
                new CorrectionOption(SaleCorrectionType.Void, "Void sale"),
                new CorrectionOption(SaleCorrectionType.Return, "Return sale")
            },
            DisplayMemberPath = nameof(CorrectionOption.Label),
            SelectedValuePath = nameof(CorrectionOption.Type),
            SelectedIndex = 0
        };
        var dialog = CreateFormDialog("Void or return sale", 460);
        var content = new StackPanel();
        AddField(content, "Receipt number", receiptBox);
        AddField(content, "Action", typeBox);
        AddField(content, "Reason (required)", reasonBox);
        var errorText = new TextBlock
        {
            Foreground = Brushes.Firebrick,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 8)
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
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        });
        var confirmButton = new Button
        {
            Content = "Record correction",
            Padding = new Thickness(14, 8, 14, 8),
            Background = (Brush)FindResource("JamiiRed"),
            Foreground = Brushes.White,
            IsDefault = true
        };
        confirmButton.Click += (_, _) =>
        {
            if (typeBox.SelectedItem is not CorrectionOption option)
            {
                errorText.Text = "Choose an action.";
                return;
            }

            try
            {
                var result = App.SaleCorrection.CorrectSale(new SaleCorrectionRequest(
                    _currentUser!.UserId,
                    receiptBox.Text,
                    option.Type,
                    reasonBox.Text));
                dialog.DialogResult = true;
                MessageBox.Show(
                    this,
                    $"{(option.Type == SaleCorrectionType.Void ? "Sale voided" : "Sale returned")}.\n"
                    + $"Correction receipt: {result.CorrectionReceiptNumber}\n"
                    + $"Cash refunded: {FormatKes(result.RefundedCashKes)}\n"
                    + $"Items restocked: {result.RestockedItemCount}",
                    "Sale correction recorded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (ArgumentException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (KeyNotFoundException exception)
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
                errorText.Text = $"Could not record the correction: {exception.Message}";
            }
        };
        buttons.Children.Add(confirmButton);
        content.Children.Add(buttons);
        dialog.Content = new Border { Padding = new Thickness(24), Child = content };
        if (dialog.ShowDialog() == true)
        {
            RefreshProductDataViews();
        }
    }

    private sealed record CorrectionOption(SaleCorrectionType Type, string Label);

    private void ReprintReceipt_Click(object sender, RoutedEventArgs e)
    {
        var receiptNumber = PromptReceiptNumber();
        if (receiptNumber is null)
        {
            return;
        }

        PrintSavedReceipt(receiptNumber);
    }

    private void PrintSavedReceipt(string receiptNumber)
    {
        try
        {
            var receipt = App.Store.FindReceipt(receiptNumber);
            if (receipt is null)
            {
                MessageBox.Show(
                    this,
                    $"No completed sale was found with receipt number '{receiptNumber}'.",
                    "Receipt not found",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            PrintReceipt(receipt);
        }
        catch (SqliteException exception)
        {
            MessageBox.Show(
                this,
                $"Could not load the saved receipt: {exception.Message}",
                "Receipt lookup failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "POS server unavailable",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (InvalidDataException exception)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "Receipt data problem",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private string? PromptReceiptNumber()
    {
        var receiptBox = new TextBox { FontSize = 18, Padding = new Thickness(8) };
        var dialog = CreateFormDialog("Reprint receipt", 420);
        var content = new StackPanel();
        AddField(content, "Receipt number", receiptBox);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(new Button
        {
            Content = "Cancel",
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        });
        var findButton = new Button
        {
            Content = "Find receipt",
            Padding = new Thickness(14, 8, 14, 8),
            Background = (Brush)FindResource("JamiiRed"),
            Foreground = Brushes.White,
            IsDefault = true
        };
        findButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(receiptBox.Text))
            {
                receiptBox.Focus();
                return;
            }

            dialog.DialogResult = true;
        };
        buttons.Children.Add(findButton);
        content.Children.Add(buttons);
        dialog.Content = new Border { Padding = new Thickness(24), Child = content };
        return dialog.ShowDialog() == true ? receiptBox.Text.Trim() : null;
    }

    private void PrintReceipt(ReceiptSnapshot receipt)
    {
        try
        {
            if (ReceiptPrinter.Print(receipt))
            {
                SetStatus($"Receipt {receipt.ReceiptNumber} sent to the selected printer.");
            }
        }
        catch (PrintQueueException exception)
        {
            MessageBox.Show(
                this,
                $"The printer could not print this receipt: {exception.Message}",
                "Printing failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (PrintSystemException exception)
        {
            MessageBox.Show(
                this,
                $"The printer could not print this receipt: {exception.Message}",
                "Printing failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "Printing failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (ArgumentException exception)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "Printing failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TillPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        var query = SearchBox.Text.Trim();
        SearchResultsList.ItemsSource = string.IsNullOrEmpty(query)
            ? GetAllProductResults()
            : SearchProducts(query);
        if (SearchResultsList.Items.Count > 0 && SearchResultsList.SelectedIndex < 0)
        {
            SearchResultsList.SelectedIndex = 0;
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            return;
        }

        var query = SearchBox.Text.Trim();
        var products = SearchProducts(query);
        var exactBarcode = products.FirstOrDefault(product =>
            string.Equals(product.Barcode, query, StringComparison.OrdinalIgnoreCase));
        if (exactBarcode is not null)
        {
            AddProduct(exactBarcode);
            SearchBox.Clear();
            e.Handled = true;
            return;
        }

        SearchResultsList.ItemsSource = products;
        if (products.Count > 0)
        {
            SearchResultsList.SelectedIndex = 0;
        }

        e.Handled = true;
    }

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            return;
        }

        SearchResultsList.ItemsSource = SearchProducts(SearchBox.Text.Trim());
        if (SearchResultsList.Items.Count > 0)
        {
            SearchResultsList.SelectedIndex = 0;
        }
    }

    private void AddSelectedProduct_Click(object sender, RoutedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is ProductLookupResult product)
        {
            AddProduct(product);
        }
        else
        {
            SetStatus("Select a product from the search results first.");
        }
    }

    private IReadOnlyList<ProductLookupResult> SearchProducts(string query)
    {
        try
        {
            return App.Store.SearchProducts(query);
        }
        catch (SqliteException exception)
        {
            SetStatus($"Product search failed: {exception.Message}");
            return [];
        }
        catch (InvalidOperationException exception)
        {
            SetStatus(exception.Message);
            return [];
        }
    }

    private IReadOnlyList<ProductLookupResult> GetAllProductResults()
    {
        try
        {
            return App.ProductCatalog
                .FindProducts(null, 30)
                .Select(ToLookupResult)
                .ToList();
        }
        catch (SqliteException exception)
        {
            SetStatus($"Could not load products: {exception.Message}");
            return [];
        }
        catch (InvalidOperationException exception)
        {
            SetStatus(exception.Message);
            return [];
        }
    }

    private static ProductLookupResult ToLookupResult(CatalogProduct product) =>
        new(
            product.ProductId,
            product.Name,
            product.Category,
            product.Barcode,
            product.SellingPriceKes,
            product.StockQuantity,
            product.TracksStock);

    private void AddProduct(ProductLookupResult product)
    {
        var existingLine = _cartLines.FirstOrDefault(line => line.Product.ProductId == product.ProductId);
        if (existingLine is not null)
        {
            if (product.TracksStock && existingLine.Quantity >= product.StockQuantity)
            {
                SetStatus($"Only {product.StockQuantity} {product.Name} currently in stock.");
                return;
            }

            existingLine.Quantity++;
            SetStatus($"Added another {product.Name}.");
            return;
        }

        if (product.TracksStock && product.StockQuantity == 0)
        {
            SetStatus($"{product.Name} is out of stock.");
            return;
        }

        var line = new CartLineViewModel(product);
        _cartLines.Add(line);
        SetStatus($"Added {product.Name}.");
    }

    private void IncreaseQuantity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line })
        {
            if (line.Product.TracksStock && line.Quantity >= line.Product.StockQuantity)
            {
                SetStatus($"Only {line.Product.StockQuantity} {line.Name} currently in stock.");
                return;
            }

            line.Quantity++;
        }
    }

    private void DecreaseQuantity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line } && line.Quantity > 1)
        {
            line.Quantity--;
        }
    }

    private void RemoveLine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartLineViewModel line })
        {
            _cartLines.Remove(line);
            SetStatus($"Removed {line.Name} from this sale.");
        }
    }

    private void CartLines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _pendingSaleRequestId = null;
        if (e.OldItems is not null)
        {
            foreach (CartLineViewModel line in e.OldItems)
            {
                line.PropertyChanged -= CartLine_PropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (CartLineViewModel line in e.NewItems)
            {
                line.PropertyChanged += CartLine_PropertyChanged;
            }
        }

        UpdateTotals();
    }

    private void CartLine_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _pendingSaleRequestId = null;
        UpdateTotals();
    }

    private void SaleDiscountBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _pendingSaleRequestId = null;
        UpdateTotals();
    }

    private void CashTenderedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _pendingSaleRequestId = null;
        UpdateTotals();
    }

    private void UpdateTotals()
    {
        if (!IsLoaded)
        {
            return;
        }

        CartCountText.Text = $"{_cartLines.Sum(line => line.Quantity)} item(s)";

        if (_cartLines.Count == 0)
        {
            SubtotalText.Text = FormatKes(0);
            LineDiscountTotalText.Text = FormatKes(0);
            TotalText.Text = FormatKes(0);
            ChangeText.Text = FormatKes(0);
            ValidationText.Text = string.Empty;
            CompleteSaleButton.IsEnabled = false;
            return;
        }

        try
        {
            var lineInputs = new List<SaleLineInput>(_cartLines.Count);
            long lineDiscountTotal = 0;
            foreach (var line in _cartLines)
            {
                if (!line.TryGetDiscount(out var lineDiscount))
                {
                    throw new ArgumentException($"Enter a whole-shilling discount for {line.Name}.");
                }

                lineInputs.Add(new SaleLineInput(line.Quantity, line.UnitPriceKes, lineDiscount));
                lineDiscountTotal = checked(lineDiscountTotal + lineDiscount);
            }

            if (!long.TryParse(
                    SaleDiscountBox.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var saleDiscount))
            {
                throw new ArgumentException("Enter the sale discount as a whole number of shillings.");
            }

            var totals = SaleCalculator.Calculate(lineInputs, saleDiscount);
            SubtotalText.Text = FormatKes(totals.SubtotalKes);
            LineDiscountTotalText.Text = FormatKes(lineDiscountTotal);
            TotalText.Text = FormatKes(totals.TotalKes);
            ValidationText.Text = string.Empty;

            if (long.TryParse(
                    CashTenderedBox.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var cashTendered)
                && cashTendered >= 0)
            {
                var change = cashTendered - totals.TotalKes;
                ChangeText.Text = change >= 0
                    ? FormatKes(change)
                    : $"Short by {FormatKes(-change)}";
                CompleteSaleButton.IsEnabled = totals.TotalKes > 0 && change >= 0;
            }
            else
            {
                ChangeText.Text = FormatKes(0);
                CompleteSaleButton.IsEnabled = false;
            }
        }
        catch (ArgumentException exception)
        {
            ValidationText.Text = exception.Message;
            CompleteSaleButton.IsEnabled = false;
        }
        catch (OverflowException)
        {
            ValidationText.Text = "The sale amount is too large.";
            CompleteSaleButton.IsEnabled = false;
        }
    }

    private void CompleteSale_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser is null)
        {
            SetStatus("Sign in before completing a sale.");
            return;
        }

        if (!long.TryParse(
                CashTenderedBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var cashTendered))
        {
            ValidationText.Text = "Enter the cash received as a whole number of shillings.";
            return;
        }

        if (!long.TryParse(
                SaleDiscountBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var saleDiscount))
        {
            ValidationText.Text = "Enter the sale discount as a whole number of shillings.";
            return;
        }

        var lines = new List<CheckoutLineRequest>(_cartLines.Count);
        foreach (var line in _cartLines)
        {
            if (!line.TryGetDiscount(out var lineDiscount))
            {
                ValidationText.Text = $"Enter a whole-shilling discount for {line.Name}.";
                return;
            }

            lines.Add(new CheckoutLineRequest(line.Product.ProductId, line.Quantity, lineDiscount));
        }

        PosUser? managerApprover = null;
        string? managerPin = null;
        long discountThreshold;
        try
        {
            discountThreshold = App.Store.GetManagerDiscountThresholdKes();
        }
        catch (InvalidDataException exception)
        {
            ValidationText.Text = exception.Message;
            return;
        }
        catch (SqliteException exception)
        {
            ValidationText.Text = $"Could not read the discount setting: {exception.Message}";
            return;
        }
        catch (InvalidOperationException exception)
        {
            ValidationText.Text = exception.Message;
            return;
        }

        var totalDiscount = lines.Aggregate(
            saleDiscount,
            (total, line) => checked(total + line.DiscountKes));
        if (totalDiscount > discountThreshold)
        {
            if (!TryPromptManager(out managerApprover, out managerPin))
            {
                SetStatus("Manager approval was cancelled.");
                return;
            }
        }

        try
        {
            var requestId = _pendingSaleRequestId ??= Guid.NewGuid();
            var completedSale = App.Store.CompleteCashSale(new CashSaleRequest(
                _currentUser.UserId,
                lines,
                saleDiscount,
                cashTendered,
                managerApprover?.UserId,
                managerPin,
                requestId));

            _pendingSaleRequestId = null;
            ClearSale();
            SetStatus($"Sale {completedSale.ReceiptNumber} completed. Change: {FormatKes(completedSale.ChangeKes)}.");
            var printNow = MessageBox.Show(
                this,
                $"Sale completed\nReceipt: {completedSale.ReceiptNumber}\nTotal: {FormatKes(completedSale.TotalKes)}\nChange: {FormatKes(completedSale.ChangeKes)}\n\nPrint this receipt now?",
                "Sale complete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (printNow == MessageBoxResult.Yes)
            {
                PrintSavedReceipt(completedSale.ReceiptNumber);
            }

            SearchBox.Focus();
        }
        catch (InvalidOperationException exception)
        {
            ValidationText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ValidationText.Text = exception.Message;
        }
        catch (ArgumentException exception)
        {
            ValidationText.Text = exception.Message;
        }
        catch (InvalidDataException exception)
        {
            ValidationText.Text = exception.Message;
        }
        catch (OverflowException)
        {
            ValidationText.Text = "The sale amount is too large.";
        }
        catch (SqliteException exception)
        {
            ValidationText.Text = $"The sale could not be saved: {exception.Message}";
        }
    }

    private bool TryPromptManager(out PosUser? manager, out string? pin)
    {
        var nameBox = new TextBox { FontSize = 18, Padding = new Thickness(8) };
        var pinBox = new PasswordBox { FontSize = 18, Padding = new Thickness(8) };
        var dialog = CreateFormDialog("Manager approval required", 420);
        var content = new StackPanel();
        AddField(content, "Manager name", nameBox);
        AddField(content, "Manager PIN", pinBox);
        var errorText = new TextBlock
        {
            Foreground = Brushes.Firebrick,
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
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        });
        var approveButton = new Button
        {
            Content = "Approve",
            Padding = new Thickness(14, 8, 14, 8),
            Background = (Brush)FindResource("JamiiRed"),
            Foreground = Brushes.White,
            IsDefault = true
        };
        PosUser? approvedManager = null;
        string? approvedPin = null;
        approveButton.Click += (_, _) =>
        {
            try
            {
                var user = App.Store.VerifyCredentials(nameBox.Text, pinBox.Password);
                if (user?.Role != PosUserRole.Manager)
                {
                    errorText.Text = "The name or PIN is not an active manager account.";
                    pinBox.Clear();
                    pinBox.Focus();
                    return;
                }

                approvedManager = user;
                approvedPin = pinBox.Password;
                dialog.DialogResult = true;
            }
            catch (ArgumentException exception)
            {
                errorText.Text = exception.Message;
                pinBox.Clear();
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
        buttons.Children.Add(approveButton);
        content.Children.Add(buttons);
        dialog.Content = new Border { Padding = new Thickness(24), Child = content };

        var accepted = dialog.ShowDialog() == true;
        manager = accepted ? approvedManager : null;
        pin = accepted ? approvedPin : null;
        return accepted && manager is not null && pin is not null;
    }

    private void ClearSale()
    {
        _cartLines.Clear();
        SaleDiscountBox.Text = "0";
        CashTenderedBox.Clear();
        SearchBox.Clear();
        SearchResultsList.ItemsSource = null;
        UpdateTotals();
    }

    private Window CreateFormDialog(string title, double width) => new()
    {
        Owner = this,
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        MinHeight = 250,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Brushes.White,
        Content = new Border
        {
            Padding = new Thickness(24),
            Child = new StackPanel()
        }
    };

    private static void AddField(Panel panel, string label, Control field)
    {
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 15,
            Margin = new Thickness(0, 8, 0, 4)
        });
        panel.Children.Add(field);
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";

    private static string RoleName(PosUserRole role) => role switch
    {
        PosUserRole.Cashier => "Cashier",
        PosUserRole.Manager => "Manager",
        _ => "User"
    };

    private void SetStatus(string message) => StatusText.Text = message;
}
