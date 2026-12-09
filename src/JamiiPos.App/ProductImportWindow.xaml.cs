using System.IO;
using System.Text;
using System.Windows;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace JamiiPos.App;

public partial class ProductImportWindow : Window
{
    private readonly PosUser _manager;
    private ProductImportPreview? _preview;

    public ProductImportWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
    }

    private void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose product spreadsheet",
            Filter = "Product spreadsheet (*.csv;*.xlsx)|*.csv;*.xlsx|CSV files (*.csv)|*.csv|Excel workbooks (*.xlsx)|*.xlsx",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _preview = dialog.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                ? App.ProductImport.PreviewExcel(dialog.FileName)
                : App.ProductImport.PreviewCsv(dialog.FileName);
            FileText.Text = _preview.FileName;
            PreviewGrid.ItemsSource = _preview.Rows;
            ImportButton.IsEnabled = _preview.ValidRowCount > 0;
            StatusText.Text = _preview.ErrorRowCount == 0
                ? $"{_preview.ValidRowCount} valid rows ready to import."
                : $"{_preview.ValidRowCount} valid rows; {_preview.ErrorRowCount} rows have errors and will be skipped.";
        }
        catch (InvalidDataException exception)
        {
            _preview = null;
            PreviewGrid.ItemsSource = null;
            ImportButton.IsEnabled = false;
            StatusText.Text = exception.Message;
        }
        catch (IOException exception)
        {
            _preview = null;
            PreviewGrid.ItemsSource = null;
            ImportButton.IsEnabled = false;
            StatusText.Text = $"Could not read the file: {exception.Message}";
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException)
        {
            _preview = null;
            PreviewGrid.ItemsSource = null;
            ImportButton.IsEnabled = false;
            StatusText.Text = $"Could not read the spreadsheet: {exception.Message}";
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null)
        {
            StatusText.Text = "Choose a valid spreadsheet first.";
            return;
        }

        var validRows = _preview.Rows
            .Where(row => row.Error is null)
            .ToList();
        if (validRows.Count == 0)
        {
            StatusText.Text = "There are no valid rows to import.";
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            $"Import {_preview.ValidRowCount} valid rows?\n"
            + "Existing products are matched by stable ProductId first, then barcode.",
            "Confirm product import",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var result = App.ProductImport.Import(_manager.UserId, validRows);
            ImportButton.IsEnabled = false;
            StatusText.Text =
                $"Import complete: {result.AddedCount} added, {result.UpdatedCount} updated.";
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Import failed and was rolled back: {exception.Message}";
        }
    }

    private void DownloadTemplate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save product import template",
            FileName = "JamiiProductsTemplate.csv",
            Filter = "CSV files (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var template = new StringBuilder();
        template.AppendLine(
            "Name,Category,Barcode,PurchasePriceKes,SellingPriceKes,StockQuantity,ReorderLevel,TracksStock,SupplierName,ProductId");
        template.AppendLine(
            "A4 Exercise Book 96 Pages,stationery,JB-STAT-001,35,50,80,20,true,East Africa Paper Suppliers,");
        template.AppendLine(
            "Photocopy A4 Black and White,services,JB-SERVICE-001,0,5,0,0,false,,");
        File.WriteAllText(dialog.FileName, template.ToString(), Encoding.UTF8);
        StatusText.Text = $"Template saved to {dialog.FileName}.";
    }
}
