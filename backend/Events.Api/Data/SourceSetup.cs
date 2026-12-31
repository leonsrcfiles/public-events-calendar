using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Adds the Sources table, EventSuggestions.SourceId and the TimeUnknown columns (Events, EventSuggestions) to databases
// made before them, on SQLite (local) and Azure SQL (no migrations yet: EnsureCreated doesn't add tables or columns to an existing database).
public static class SourceSetup
{
    /// <summary>
    /// Creates what's missing; true when the Sources table is new. Runs before anything reads whole Events or EventSuggestions rows, and
    /// again after BotSetup, which may only just have made that table on an old SQLite file.
    /// </summary>
    public static bool EnsureSchema(EventsDbContext db)
    {
        var sqlite = db.Database.IsSqlite();
        var created = false;

        if (!TableExists(db, "Sources"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """
                  CREATE TABLE "Sources" (
                      "Id" INTEGER NOT NULL CONSTRAINT "PK_Sources" PRIMARY KEY AUTOINCREMENT,
                      "Name" TEXT NOT NULL,
                      "Url" TEXT NOT NULL DEFAULT '',
                      "Categories" TEXT NOT NULL DEFAULT ''
                  );
                  """
                : """
                  CREATE TABLE [dbo].[Sources] (
                      [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Sources] PRIMARY KEY,
                      [Name] nvarchar(100) NOT NULL,
                      [Url] nvarchar(500) NOT NULL CONSTRAINT [DF_Sources_Url] DEFAULT N'',
                      [Categories] nvarchar(700) NOT NULL CONSTRAINT [DF_Sources_Categories] DEFAULT N''
                  );
                  """);
            created = true;
        }

        if (TableExists(db, "EventSuggestions") && !ColumnExists(db, "EventSuggestions", "SourceId"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """ALTER TABLE "EventSuggestions" ADD COLUMN "SourceId" INTEGER NULL"""
                : "ALTER TABLE [dbo].[EventSuggestions] ADD [SourceId] int NULL");
        }

        foreach (var table in new[] { "Events", "EventSuggestions" })
        {
            if (!TableExists(db, table) || ColumnExists(db, table, "TimeUnknown")) continue;
            // The table names are the two above, never user input.
#pragma warning disable EF1002
            db.Database.ExecuteSqlRaw(sqlite
                ? $"ALTER TABLE \"{table}\" ADD COLUMN \"TimeUnknown\" INTEGER NOT NULL DEFAULT 0"
                : $"ALTER TABLE [dbo].[{table}] ADD [TimeUnknown] bit NOT NULL CONSTRAINT [DF_{table}_TimeUnknown] DEFAULT 0");
#pragma warning restore EF1002
        }
        return created;
    }

    /// <summary>The first source, added once, when the table is new (needs the categories to be set up).</summary>
    public static void Seed(EventsDbContext db)
    {
        if (db.Sources.Any()) return;
        db.Sources.Add(new Source
        {
            Name = "SEATTLE AREA PUNK SHOWS",
            Url = "https://seattleareapunkshows.org/",
            Categories = db.Categories.Any(c => c.Name == "PUNK") ? "PUNK" : string.Empty,
        });
        db.SaveChanges();
    }

    private static bool TableExists(EventsDbContext db, string table) => Scalar(db, db.Database.IsSqlite()
        ? $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'"
        : $"SELECT CASE WHEN OBJECT_ID(N'dbo.{table}', N'U') IS NULL THEN 0 ELSE 1 END") > 0;

    private static bool ColumnExists(EventsDbContext db, string table, string column) => Scalar(db, db.Database.IsSqlite()
        ? $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'"
        : $"SELECT CASE WHEN COL_LENGTH(N'dbo.{table}', N'{column}') IS NULL THEN 0 ELSE 1 END") > 0;

    // Table and column names here are constants from this file, never user input.
    private static long Scalar(EventsDbContext db, string sql)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
