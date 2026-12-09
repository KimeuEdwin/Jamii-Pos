using System.IO;
using System.Windows;
using JamiiPos.Infrastructure.Backup;
using JamiiPos.Infrastructure.Checkout;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace JamiiPos.App;

public partial class BackupWindow : Window
{
    private readonly PosUser _manager;

    public BackupWindow(PosUser manager)
    {
        InitializeComponent();
        _manager = manager;
        FolderBox.Text = App.Backup.GetBackupFolder() ?? string.Empty;
        StatusText.Text = FolderBox.Text.Length == 0
            ? "No automatic backup folder is configured."
            : "Automatic daily backup is configured.";
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose automatic backup folder",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            FolderBox.Text = dialog.FolderName;
        }
    }

    private void SaveFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.Backup.SetBackupFolder(_manager.UserId, FolderBox.Text);
            StatusText.Text = $"Automatic backup folder saved: {FolderBox.Text}";
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (IOException exception)
        {
            StatusText.Text = $"Could not create or access the folder: {exception.Message}";
        }
    }

    private void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(FolderBox.Text))
            {
                StatusText.Text = "Choose and save a backup folder first.";
                return;
            }

            App.Backup.SetBackupFolder(_manager.UserId, FolderBox.Text);
            var result = App.Backup.CreateBackup(
                Path.Combine(
                    FolderBox.Text,
                    $"JamiiPos-{DateTime.Now:yyyy-MM-dd-HHmmss}.db"));
            StatusText.Text =
                $"Backup created: {result.BackupFilePath} ({result.SizeBytes:N0} bytes).";
        }
        catch (ArgumentException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (IOException exception)
        {
            StatusText.Text = $"Backup failed: {exception.Message}";
        }
        catch (InvalidDataException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Backup failed: {exception.Message}";
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose Jamii POS backup",
            Filter = "Jamii POS database (*.db)|*.db|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "Restore this backup now?\n\n"
            + "The current database will be replaced. A safety copy of the current database will be made first.\n"
            + "The app must be restarted after restore.",
            "Confirm database restore",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            App.Backup.RestoreFromBackup(_manager.UserId, dialog.FileName);
            StatusText.Text =
                "Restore completed. Close and restart Jamii POS before continuing.";
            MessageBox.Show(
                this,
                "Restore completed. Close and restart Jamii POS now.",
                "Restore complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (InvalidDataException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (IOException exception)
        {
            StatusText.Text = $"Restore failed: {exception.Message}";
        }
        catch (SqliteException exception)
        {
            StatusText.Text = $"Restore failed: {exception.Message}";
        }
    }
}
