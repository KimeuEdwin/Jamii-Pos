using JamiiPos.Infrastructure.Backup;
using Microsoft.Data.Sqlite;

namespace JamiiPos.Server.Services;

internal sealed class DailyBackupService(
    BackupStore backupStore,
    ILogger<DailyBackupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateOnly? lastBackupDate = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));

        do
        {
            if (lastBackupDate != DateOnly.FromDateTime(DateTime.Today))
            {
                try
                {
                    if (backupStore.RunDailyAutomaticBackup() is not null)
                    {
                        lastBackupDate = DateOnly.FromDateTime(DateTime.Today);
                    }
                }
                catch (IOException exception)
                {
                    logger.LogError(exception, "Automatic POS backup could not access its destination.");
                }
                catch (UnauthorizedAccessException exception)
                {
                    logger.LogError(exception, "Automatic POS backup was denied access to its destination.");
                }
                catch (SqliteException exception)
                {
                    logger.LogError(exception, "Automatic POS backup could not read the database.");
                }
                catch (InvalidDataException exception)
                {
                    logger.LogError(exception, "Automatic POS backup did not produce a valid database copy.");
                }
                catch (InvalidOperationException exception)
                {
                    logger.LogError(exception, "Automatic POS backup could not be completed.");
                }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
