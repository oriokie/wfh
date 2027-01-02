using Microsoft.EntityFrameworkCore;

namespace Workforce;

/// <summary>Adds columns introduced after the first live install. Safe to run on every startup.</summary>
public static class SchemaUpgrade
{
    public static async Task Apply(WorkforceDb db)
    {
        if (!await db.Database.CanConnectAsync()) return;
        if (!await TableExists(db, "People")) return;
        var sqlite = db.Database.IsSqlite();
        var maria = db.Database.IsMySql();
        await AddColumn(db, sqlite, maria, "People", "Birthday", "date NULL");
        await AddColumn(db, sqlite, maria, "People", "HiredOn", "date NULL");
        await AddColumn(db, sqlite, maria, "Accounts", "Allowance", Decimal(sqlite, maria) + " NOT NULL DEFAULT 0");
        await AddColumn(db, sqlite, maria, "Accounts", "CarriedForward", Decimal(sqlite, maria) + " NOT NULL DEFAULT 0");
        await AddColumn(db, sqlite, maria, "Accounts", "Uncapped", Bit(sqlite, maria) + " NOT NULL DEFAULT 0");
        await AddColumn(db, sqlite, maria, "Requests", "Portion", Text(sqlite, maria, 16) + " NOT NULL DEFAULT 'Full'");
        await Backfill(db, sqlite, maria);
    }

    private static string Decimal(bool sqlite, bool maria) => sqlite ? "TEXT" : "decimal(10,2)";
    private static string Bit(bool sqlite, bool maria) => sqlite ? "INTEGER" : maria ? "tinyint(1)" : "bit";
    private static string Text(bool sqlite, bool maria, int length) =>
        sqlite ? "TEXT" : maria ? $"varchar({length})" : $"nvarchar({length})";

    private static async Task Backfill(WorkforceDb db, bool sqlite, bool maria)
    {
        await db.Database.ExecuteSqlRawAsync(sqlite
            ? "UPDATE Accounts SET Allowance = Days WHERE Allowance = 0 AND Days > 0"
            : maria
                ? "UPDATE `Accounts` SET `Allowance` = `Days` WHERE `Allowance` = 0 AND `Days` > 0"
                : "UPDATE [Accounts] SET [Allowance] = [Days] WHERE [Allowance] = 0 AND [Days] > 0");
        await db.Database.ExecuteSqlRawAsync(sqlite
            ? "UPDATE Requests SET Portion = 'Full' WHERE Portion IS NULL OR Portion = ''"
            : maria
                ? "UPDATE `Requests` SET `Portion` = 'Full' WHERE `Portion` IS NULL OR `Portion` = ''"
                : "UPDATE [Requests] SET [Portion] = 'Full' WHERE [Portion] IS NULL OR [Portion] = ''");
    }

    private static async Task<bool> TableExists(WorkforceDb db, string table)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlite()
                ? $"SELECT 1 FROM {table} LIMIT 1"
                : db.Database.IsMySql() ? $"SELECT 1 FROM `{table}` LIMIT 1" : $"SELECT TOP 1 1 FROM [{table}]");
            return true;
        }
        catch { return false; }
    }

    private static async Task AddColumn(WorkforceDb db, bool sqlite, bool maria, string table, string column, string definition)
    {
        if (await ColumnExists(db, sqlite, maria, table, column)) return;
        var sql = sqlite ? $"ALTER TABLE {table} ADD COLUMN {column} {definition}"
            : maria ? $"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}"
            : $"ALTER TABLE [{table}] ADD [{column}] {definition}";
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task<bool> ColumnExists(WorkforceDb db, bool sqlite, bool maria, string table, string column)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        if (command.Connection!.State != System.Data.ConnectionState.Open)
            await command.Connection.OpenAsync();
        command.CommandText = sqlite
            ? $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'"
            : maria
                ? $"SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='{table}' AND COLUMN_NAME='{column}'"
                : $"SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME='{table}' AND COLUMN_NAME='{column}'";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result) > 0;
    }
}
