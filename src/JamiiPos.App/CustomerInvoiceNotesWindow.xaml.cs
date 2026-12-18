using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using JamiiPos.App.Printing;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;

namespace JamiiPos.App;

public partial class CustomerInvoiceNotesWindow : Window
{
    private readonly PosUser _manager;
    private SalesDocumentSnapshot _invoice;

    public CustomerInvoiceNotesWindow(PosUser manager, SalesDocumentSnapshot invoice)
    {
        InitializeComponent();
        _manager = manager;
        _invoice = invoice;
        CreditNoteButton.IsEnabled = invoice.Status == "issued";
        DebitNoteButton.IsEnabled = invoice.Status == "issued";
        RefreshNotes();
    }

    private void CreditNote_Click(object sender, RoutedEventArgs e) =>
        IssueNote(CustomerInvoiceNoteType.Credit);

    private void DebitNote_Click(object sender, RoutedEventArgs e) =>
        IssueNote(CustomerInvoiceNoteType.Debit);

    private void PrintSelected_Click(object sender, RoutedEventArgs e) => PrintSelected();

    private void NotesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => PrintSelected();

    private void IssueNote(CustomerInvoiceNoteType type)
    {
        if (_invoice.Status != "issued")
        {
            StatusText.Text = "This invoice has already been corrected; no more notes can be issued.";
            return;
        }

        var editor = new CustomerInvoiceNoteEditorWindow(_manager, _invoice, type)
        {
            Owner = this
        };
        if (editor.ShowDialog() != true || editor.SavedNote is not CustomerInvoiceNoteSnapshot saved)
        {
            return;
        }

        RefreshNotes();
        if (MessageBox.Show(
                this,
                $"{saved.TypeLabel} {saved.NoteNumber} was issued. Print it now?",
                "Customer note issued",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            PrintNote(saved);
        }
    }

    private void PrintSelected()
    {
        if (NotesGrid.SelectedItem is not CustomerInvoiceNoteSnapshot note)
        {
            StatusText.Text = "Select a customer note to print.";
            return;
        }

        PrintNote(note);
    }

    private void PrintNote(CustomerInvoiceNoteSnapshot note)
    {
        try
        {
            if (CustomerInvoiceNotePrinter.Print(note, App.ShopSettings.GetSettings()))
            {
                StatusText.Text = $"{note.TypeLabel} {note.NoteNumber} sent to the selected printer.";
            }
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

    private void RefreshNotes()
    {
        try
        {
            _invoice = App.SalesDocuments.GetDocument(_invoice.DocumentId)
                ?? throw new KeyNotFoundException("The selected invoice could not be reloaded.");
            InvoiceSummaryText.Text =
                $"{_invoice.DocumentNumber} · {_invoice.CustomerName} · {_invoice.CustomerPhone}";
            InvoiceBalanceText.Text =
                $"Invoice total {FormatKes(_invoice.TotalKes)} · "
                + $"Credit notes {FormatKes(_invoice.CreditNotesKes)} · "
                + $"Debit notes {FormatKes(_invoice.DebitNotesKes)} · "
                + $"Balance due {FormatKes(_invoice.BalanceKes)}";
            CreditNoteButton.IsEnabled = _invoice.Status == "issued";
            DebitNoteButton.IsEnabled = _invoice.Status == "issued";
            var notes = App.CustomerInvoiceNotes.FindNotes(_invoice.DocumentNumber)
                .Where(note => note.InvoiceDocumentId == _invoice.DocumentId)
                .ToArray();
            NotesGrid.ItemsSource = notes;
            StatusText.Text = $"{notes.Length} note(s) for this invoice. Double-click a note to reprint.";
        }
        catch (SqliteException exception)
        {
            NotesGrid.ItemsSource = null;
            StatusText.Text = $"Could not load customer notes: {exception.Message}";
        }
        catch (InvalidDataException exception)
        {
            NotesGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            NotesGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
        catch (KeyNotFoundException exception)
        {
            NotesGrid.ItemsSource = null;
            StatusText.Text = exception.Message;
        }
    }

    private static string FormatKes(long amountKes) =>
        $"KES {amountKes.ToString("N0", CultureInfo.InvariantCulture)}";
}
