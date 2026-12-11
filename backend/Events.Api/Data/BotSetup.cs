using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Runs at startup, in every environment: creates the event bot's tables on older SQLite files.
public static class BotSetup
{
    public static void Initialize(EventsDbContext db)
    {
        EnsureTables(db);

        // A run that was going when the app stopped will never finish: close it.
        // In Azure the API and the daily bot job share the database and start separately, so a run that started
        // recently may belong to the other one: only close runs more than two hours old there.
        var startedBefore = db.Database.IsSqlite() ? DateTime.MaxValue : DateTime.UtcNow.AddHours(-2);
        foreach (var run in db.BotRuns.Where(r => r.FinishedUtc == null && r.StartedUtc < startedBefore))
        {
            run.FinishedUtc = DateTime.UtcNow;
            run.Log += "Stopped: the app was restarted during this check.\n";
        }
        db.SaveChanges();
    }

    // EnsureCreated doesn't add new tables to an existing SQLite file, so add these by hand.
    // (When moving to Azure SQL with migrations, a migration replaces this.)
    private static void EnsureTables(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return;

        if (!TableExists(db, "EventSuggestions"))
        {
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE "EventSuggestions" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_EventSuggestions" PRIMARY KEY,
                    "LocationId" INTEGER NULL,
                    "Location" TEXT NOT NULL DEFAULT '',
                    "Title" TEXT NOT NULL,
                    "Description" TEXT NOT NULL DEFAULT '',
                    "Category" TEXT NOT NULL DEFAULT '',
                    "Image" TEXT NOT NULL DEFAULT '',
                    "Start" TEXT NOT NULL,
                    "End" TEXT NULL,
                    "SourceUrl" TEXT NOT NULL DEFAULT '',
                    "SourceKey" TEXT NOT NULL DEFAULT '',
                    "Confidence" TEXT NOT NULL DEFAULT '',
                    "Notes" TEXT NOT NULL DEFAULT '',
                    "Status" TEXT NOT NULL DEFAULT 'Pending',
                    "EventId" TEXT NULL,
                    "CreatedUtc" TEXT NOT NULL,
                    "ReviewedUtc" TEXT NULL
                );
                CREATE INDEX "IX_EventSuggestions_Status" ON "EventSuggestions" ("Status");
                CREATE INDEX "IX_EventSuggestions_Start" ON "EventSuggestions" ("Start");
                """);
        }

        if (!TableExists(db, "ProcessedPosts"))
        {
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE "ProcessedPosts" (
                    "Key" TEXT NOT NULL CONSTRAINT "PK_ProcessedPosts" PRIMARY KEY,
                    "LocationId" INTEGER NULL,
                    "EventsFound" INTEGER NOT NULL DEFAULT 0,
                    "ProcessedUtc" TEXT NOT NULL
                );
                """);
        }

        if (!TableExists(db, "BotRuns"))
        {
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE "BotRuns" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_BotRuns" PRIMARY KEY AUTOINCREMENT,
                    "Trigger" TEXT NOT NULL DEFAULT '',
                    "Scope" TEXT NOT NULL DEFAULT '',
                    "StartedUtc" TEXT NOT NULL,
                    "FinishedUtc" TEXT NULL,
                    "PostsRead" INTEGER NOT NULL DEFAULT 0,
                    "EventsFound" INTEGER NOT NULL DEFAULT 0,
                    "Errors" INTEGER NOT NULL DEFAULT 0,
                    "Log" TEXT NOT NULL DEFAULT ''
                );
                """);
        }
    }

    private static bool TableExists(EventsDbContext db, string name)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        var p = cmd.CreateParameter();
        p.ParameterName = "$name";
        p.Value = name;
        cmd.Parameters.Add(p);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }
}
