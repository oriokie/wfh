using Microsoft.EntityFrameworkCore;

namespace Workforce.Tests;

public static class TestDatabase
{
    /// <summary>An isolated database on the server named by the environment, otherwise a SQLite file.</summary>
    public static void Use(DbContextOptionsBuilder options, string name)
    {
        if (Environment.GetEnvironmentVariable("WORKFORCE_TEST_SQL") is { Length: > 0 } sql)
            options.UseSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(sql) { InitialCatalog = name }.ConnectionString);
        else if (Environment.GetEnvironmentVariable("WORKFORCE_TEST_MARIADB") is { Length: > 0 } maria)
            options.UseMariaDb(new MySqlConnector.MySqlConnectionStringBuilder(maria) { Database = name }.ConnectionString);
        else
            options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = Path.Combine(Path.GetTempPath(), name + ".db"), Pooling = false }.ConnectionString);
    }
}
