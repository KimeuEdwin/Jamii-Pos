namespace JamiiPos.Infrastructure.Backup;

public sealed record BackupResult(
    string BackupFilePath,
    DateTimeOffset CreatedUtc,
    long SizeBytes);
