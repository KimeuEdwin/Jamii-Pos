using JamiiPos.Infrastructure.Database;
using Xunit;

namespace JamiiPos.Tests;

public sealed class DatabaseInitializationTests
{
    [Fact]
    public void ProductionInitializationCanCreateAnEmptyCatalogue()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosDatabaseInitializationTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var database = new SqliteDatabase(Path.Combine(directory, "production.db"));
            database.Initialize(seedSampleProducts: false);

            Assert.Equal(0, database.GetProductCount());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void DefaultInitializationStillSeedsTheDevelopmentCatalogue()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "JamiiPosDatabaseInitializationTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var database = new SqliteDatabase(Path.Combine(directory, "development.db"));
            database.Initialize();

            Assert.Equal(30, database.GetProductCount());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
