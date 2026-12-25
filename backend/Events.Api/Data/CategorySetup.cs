using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Runs at startup, in every environment.
public static class CategorySetup
{
    // The starting list, in display order. After the first run, admins manage categories in the admin portal.
    private static readonly (string Name, string Color)[] Defaults =
    [
        ("DANCE", "#2563eb"),
        ("ART", "#9333ea"),
        ("SOCIAL", "#059669"),
        ("CRUISE", "#ea580c"),
        ("KINK", "#b91c1c"),
        ("DRAG", "#db2777"),
        ("SPORTS", "#14b8a6"),
        ("FURRY", "#f97316"),
        ("TRANS", "#6366f1"),
        ("LEATHER", "#facc15"),
        ("OTHER", "#f43f5e"),
    ];

    /// <param name="databaseCreated">True when EnsureCreated just made a new database.</param>
    public static void Initialize(EventsDbContext db, bool databaseCreated)
    {
        EnsureEventImageColumn(db);
        var tableCreated = EnsureTable(db);
        EnsureGradientColumn(db);
        EnsureKeywordsColumn(db);
        EnsureGroupColumn(db);
        EnsureMiddleColorColumn(db);

        // Seed only when the table is new, so deleting every category doesn't bring the defaults back.
        if ((databaseCreated || tableCreated) && !db.Categories.Any())
        {
            var order = 0;
            db.Categories.AddRange(Defaults.Select(d => new Category { Name = d.Name, Color = d.Color, SortOrder = order++ }));
            db.SaveChanges();
        }

        // Events saved before categories were managed may say "Art", "art " etc. Store them all as "ART".
        // Events saved before an event could have several categories get their one category as the list.
        foreach (var e in db.Events.Where(x => x.Category != "" || x.Categories != ""))
        {
            // EF only writes rows whose values actually changed.
            EventCategories.Set(e, e.Category, EventCategories.Parse(e.Categories));
        }
        db.SaveChanges();
    }

    // EnsureCreated doesn't add new tables to an existing SQLite file, so add this one by hand.
    // (When moving to Azure SQL with migrations, a migration replaces this.)
    private static bool EnsureTable(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return false;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Categories'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return false;
        }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE "Categories" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Categories" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Color" TEXT NOT NULL,
                "GradientColor" TEXT NULL,
                "SortOrder" INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX "IX_Categories_Name" ON "Categories" ("Name");
            """);
        return true;
    }

    // Events tables made before event images existed have no Image column: add it.
    private static void EnsureEventImageColumn(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Events') WHERE name = 'Image'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        db.Database.ExecuteSqlRaw("""ALTER TABLE "Events" ADD COLUMN "Image" TEXT NOT NULL DEFAULT ''""");
    }

    // Categories tables made before the event bot's keywords existed have no Keywords column: add it.
    private static void EnsureKeywordsColumn(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Categories') WHERE name = 'Keywords'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        db.Database.ExecuteSqlRaw("ALTER TABLE \"Categories\" ADD COLUMN \"Keywords\" TEXT NOT NULL DEFAULT ''");
    }

    // Categories tables made before groups existed have no Group column: add it, on SQLite (local) and Azure SQL
    // (no migrations there yet; EnsureCreated doesn't add columns to an existing table).
    private static void EnsureGroupColumn(EventsDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = db.Database.IsSqlite()
                ? "SELECT COUNT(*) FROM pragma_table_info('Categories') WHERE name = 'Group'"
                : "SELECT CASE WHEN COL_LENGTH(N'dbo.Categories', N'Group') IS NULL THEN 0 ELSE 1 END";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        db.Database.ExecuteSqlRaw(db.Database.IsSqlite()
            ? "ALTER TABLE \"Categories\" ADD COLUMN \"Group\" TEXT NOT NULL DEFAULT ''"
            : "ALTER TABLE [dbo].[Categories] ADD [Group] nvarchar(40) NOT NULL CONSTRAINT [DF_Categories_Group] DEFAULT N''");
    }

    // Categories tables made before three-color gradients have no MiddleColor column: add it (SQLite and Azure SQL).
    private static void EnsureMiddleColorColumn(EventsDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = db.Database.IsSqlite()
                ? "SELECT COUNT(*) FROM pragma_table_info('Categories') WHERE name = 'MiddleColor'"
                : "SELECT CASE WHEN COL_LENGTH(N'dbo.Categories', N'MiddleColor') IS NULL THEN 0 ELSE 1 END";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        db.Database.ExecuteSqlRaw(db.Database.IsSqlite()
            ? "ALTER TABLE \"Categories\" ADD COLUMN \"MiddleColor\" TEXT NULL"
            : "ALTER TABLE [dbo].[Categories] ADD [MiddleColor] nvarchar(7) NULL");
    }

    // Categories tables made before gradients existed have no GradientColor column: add it.
    private static void EnsureGradientColumn(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Categories') WHERE name = 'GradientColor'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        db.Database.ExecuteSqlRaw("""ALTER TABLE "Categories" ADD COLUMN "GradientColor" TEXT NULL""");
    }
}
