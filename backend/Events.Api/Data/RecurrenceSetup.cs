using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Runs at startup, in every environment, before anything reads whole Events rows: adds the repeating-event columns
// and the event link column to older SQLite files (EnsureCreated doesn't add columns).
// When moving to Azure SQL with migrations, a migration replaces this.
public static class RecurrenceSetup
{
    public static void Initialize(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return;
        AddColumn(db, "Events", "Recurrence");
        AddColumn(db, "Events", "ExcludedDates");
        AddColumn(db, "Events", "Link");
        AddColumn(db, "Events", "Categories");
        AddColumn(db, "EventSuggestions", "Recurrence");
        AddColumn(db, "EventSuggestions", "ImageUrl");
    }

    private static void AddColumn(EventsDbContext db, string table, string column)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            // A table that doesn't exist yet is skipped (it will be created with the column).
            cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) == 0) return;
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        // Table and column names are the constants above, never user input.
#pragma warning disable EF1002
        db.Database.ExecuteSqlRaw($"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" TEXT NOT NULL DEFAULT ''");
#pragma warning restore EF1002
    }
}
