using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Adds the Neighborhoods table, Locations.Neighborhood, .Categories and .About to databases made before them, on SQLite
// (local) and Azure SQL (no migrations yet: EnsureCreated doesn't add tables or columns to an existing database).
// Runs first in DatabaseStartup, before anything reads whole Locations rows, and again from LocationSetup in case
// that only just made the Locations table on an old SQLite file.
public static class NeighborhoodSetup
{
    // The starting list, seeded only when the table is new. Admins manage it under Locations → Neighborhoods.
    private static readonly string[] Defaults =
    [
        "Ballard", "Beacon Hill", "Belltown", "Capitol Hill", "Central District", "Columbia City", "Downtown",
        "First Hill", "Fremont", "Georgetown", "International District", "Pioneer Square", "Queen Anne", "SoDo",
        "South Lake Union", "University District", "West Seattle",
    ];

    public static void Initialize(EventsDbContext db)
    {
        var sqlite = db.Database.IsSqlite();
        var created = false;

        if (!TableExists(db, "Neighborhoods"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """
                  CREATE TABLE "Neighborhoods" (
                      "Id" INTEGER NOT NULL CONSTRAINT "PK_Neighborhoods" PRIMARY KEY AUTOINCREMENT,
                      "Name" TEXT NOT NULL
                  );
                  CREATE UNIQUE INDEX "IX_Neighborhoods_Name" ON "Neighborhoods" ("Name");
                  """
                : """
                  CREATE TABLE [dbo].[Neighborhoods] (
                      [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Neighborhoods] PRIMARY KEY,
                      [Name] nvarchar(60) NOT NULL
                  );
                  CREATE UNIQUE INDEX [IX_Neighborhoods_Name] ON [dbo].[Neighborhoods] ([Name]);
                  """);
            created = true;
        }

        if (TableExists(db, "Locations") && !ColumnExists(db, "Locations", "Neighborhood"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """ALTER TABLE "Locations" ADD COLUMN "Neighborhood" TEXT NOT NULL DEFAULT ''"""
                : "ALTER TABLE [dbo].[Locations] ADD [Neighborhood] nvarchar(60) NOT NULL CONSTRAINT [DF_Locations_Neighborhood] DEFAULT N''");
        }

        // The categories added by themselves to events at a location (Location.Categories).
        if (TableExists(db, "Locations") && !ColumnExists(db, "Locations", "Categories"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """ALTER TABLE "Locations" ADD COLUMN "Categories" TEXT NOT NULL DEFAULT ''"""
                : "ALTER TABLE [dbo].[Locations] ADD [Categories] nvarchar(700) NOT NULL CONSTRAINT [DF_Locations_Categories] DEFAULT N''");
        }

        // The admin's text about a location (Location.About).
        if (TableExists(db, "Locations") && !ColumnExists(db, "Locations", "About"))
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """ALTER TABLE "Locations" ADD COLUMN "About" TEXT NOT NULL DEFAULT ''"""
                : "ALTER TABLE [dbo].[Locations] ADD [About] nvarchar(1000) NOT NULL CONSTRAINT [DF_Locations_About] DEFAULT N''");
        }

        if (created && !db.Neighborhoods.Any())
        {
            db.Neighborhoods.AddRange(Defaults.Select(name => new Neighborhood { Name = name }));
            db.SaveChanges();
        }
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
