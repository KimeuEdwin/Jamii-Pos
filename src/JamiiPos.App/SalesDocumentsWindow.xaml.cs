using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JamiiPos.App.Printing;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class SalesDocumentsWindow : Window
{
    private readonly PosUser _user;

    public SalesDocumentsWindow(PosUser user)
    {
        InitializeComponent();
        _user = user;
        InvoiceNotesButton.Visibility = user.Role == PosUserRole.Manager && !App.IsCentralClient
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshDocuments();
    }

    private void NewQuotation_Click(object sender, RoutedEventArgs e) =>
        CreateDocument(SalesDocumentType.Quotation);

    private void NewProforma_Click(object sender, RoutedEventArgs e) =>
        CreateDocument(SalesDocumentType.ProformaInvoice);

    private void NewInvoice_Click(object sender, RoutedEventArgs e) =>
        CreateDocument(SalesDocumentType.Invoice);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDocuments();

    private void TypeFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshDocuments();
        }
    }

    private void DocumentsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        PrintSelected();

    private void PrintSelected_Click(object sender, RoutedEventArgs e) => PrintSelected();

    private void RecordPayment_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not SalesDocumentSnapshot
            {
                Type: SalesDocumentType.Invoice
            } invoice)
        {
            StatusText.Text = "Select a final invoice to record a payment.";
            return;
        }

        if (invoice.Status != "issued")
        {
            StatusText.Text = "This invoice has already been corrected.";
            return;
        }

        if (invoice.BalanceKes <= 0)
        {
            StatusText.Text = "This invoice is already fully paid.";
            return;
        }

        var amountBox = new TextBox();
        var methodBox = new ComboBox
        {
            ItemsSource = new[] { "cash", "M-Pesa", "other" },
            SelectedIndex = 0
        };
        var referenceBox = new TextBox();
        var errorText = new TextBlock
        {
            Foreground = (Brush)FindResource("JamiiRed"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 8)
        };
        var dialog = new Window
        {
            Title = $"Record payment · {invoice.DocumentNumber}",
            Owner = this,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock
        {
            Text = $"Remaining balance: KES {invoice.BalanceKes.ToString("N0", CultureInfo.InvariantCulture)}",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        AddField(content, "Amount received (KES)", amountBox);
        AddField(content, "Payment method", methodBox);
        AddField(content, "Reference (optional)", referenceBox);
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
        var saveButton = new Button
        {
            Content = "Save payment",
            IsDefault = true,
            Style = (Style)FindResource("PrimaryButtonStyle")
        };
        SalesDocumentSnapshot? updatedInvoice = null;
        saveButton.Click += (_, _) =>
        {
            if (!long.TryParse(
                    amountBox.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var amountKes))
            {
                errorText.Text = "Enter the payment as a whole number of shillings.";
                return;
            }

            try
            {
                updatedInvoice = App.SalesDocuments.RecordPayment(new RecordInvoicePaymentRequest(
                    _user.UserId,
                    invoice.DocumentId,
                    amountKes,
                    methodBox.SelectedItem?.ToString() ?? string.Empty,
                    referenceBox.Text));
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
            catch (KeyNotFoundException exception)
            {
                errorText.Text = exception.Message;
            }
            catch (SqliteException exception)
            {
                errorText.Text = $"Could not save the payment: {exception.Message}";
            }
        };
        buttons.Children.Add(saveButton);
        content.Children.Add(buttons);
        dialog.Content = content;

        if (dialog.ShowDialog() == true && updatedInvoice is not null)
        {
            RefreshDocuments();
            DocumentsGrid.SelectedItem = DocumentsGrid.Items
                .OfType<SalesDocumentSnapshot>()
                .FirstOrDefault(document => document.DocumentId == updatedInvoice.DocumentId);
            StatusText.Text =
                $"Payment recorded. Remaining balance: KES {updatedInvoice.BalanceKes.ToString("N0", CultureInfo.InvariantCulture)}.";
        }
    }

    private void InvoiceNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_user.Role != PosUserRole.Manager || App.IsCentralClient)
        {
            StatusText.Text = "Customer invoice notes are managed by a manager on the server computer.";
            return;
        }

        if (DocumentsGrid.SelectedItem is not SalesDocumentSnapshot
            {
                Type: SalesDocumentType.Invoice
            } invoice)
        {
            StatusText.Text = "Select a final invoice to manage its credit and debit notes.";
            return;
        }

        new CustomerInvoiceNotesWindow(_user, invoice) { Owner = this }.ShowDialog();
        RefreshDocuments();
        DocumentsGrid.SelectedItem = DocumentsGrid.Items
            .OfType<SalesDocumentSnapshot>()
            .FirstOrDefault(document => document.DocumentId == invoice.DocumentId);
    }

    private void CreateDocument(SalesDocumentType type)
    {
        var editor = new SalesDocumentEditorWindow(_user, type) { Owner = this };
        if (editor.ShowDialog() != true || editor.SavedDocument is not SalesDocumentSnapshot saved)
        {
            return;
        }

        RefreshDocuments();
        DocumentsGrid.SelectedItem = DocumentsGrid.Items
            .OfType<SalesDocumentSnapshot>()
            .FirstOrDefault(document => document.DocumentId == saved.DocumentId);
        StatusText.Text = $"{saved.TypeLabel} {saved.DocumentNumber} saved.";
        if (MessageBox.Show(
                this,
                $"{saved.TypeLabel} {saved.DocumentNumber} was saved. Print it now?",
                "Document saved",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            PrintDocument(saved);
        }
    }

    private void PrintSelected()
    {
        if (DocumentsGrid.SelectedItem is not SalesDocumentSnapshot document)
        {
            StatusText.Text = "Select a document to print.";
            return;
        }

        PrintDocument(document);
    }

    private void PrintDocument(SalesDocumentSnapshot document)
    {
        try
        {
            if (SalesDocumentPrinter.Print(document, App.ShopSettings.GetSettings()))
            {
                StatusText.Text = $"{document.TypeLabel} {document.DocumentNumber} sent to the selected printer.";
            }
        }
        catch (InvalidDataException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
        }
    }

    private void RefreshDocuments()
    {
        var type = (TypeFilterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "quotation" => SalesDocumentType.Quotation,
            "proforma_invoice" => SalesDocumentType.ProformaInvoice,
            "invoice" => SalesDocumentType.Invoice,
            _ => (SalesDocumentType?)null
        };

        try
        {
            var documents = App.SalesDocuments.FindDocuments(SearchBox.Text, type);
            DocumentsGrid.ItemsSource = documents;
            StatusText.Text = $"{documents.Count} document(s) shown. Double-click a row to print.";
        }
        catch (SqliteException exception)
        {
            DocumentsGrid.ItemsSource = null;
            StatusText.Text = $"Could not load documents: {exception.Message}";
        }
        catch (InvalidDataException exception)
        {
            DocumentsGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            DocumentsGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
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
}
