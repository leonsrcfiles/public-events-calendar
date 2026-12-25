using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Adds the Taglines table to databases made before taglines existed, on SQLite (local) and Azure SQL (no migrations
// yet: EnsureCreated doesn't add tables to an existing database), and seeds it with the original tagline.
public static class TaglineSetup
{
    public const string Original = "your presence is a gift. be generous.";

    public static void Initialize(EventsDbContext db, bool databaseCreated)
    {
        var sqlite = db.Database.IsSqlite();
        var created = databaseCreated;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        bool exists;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = sqlite
                ? "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Taglines'"
                : "SELECT CASE WHEN OBJECT_ID(N'dbo.Taglines', N'U') IS NULL THEN 0 ELSE 1 END";
            exists = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        if (!exists)
        {
            db.Database.ExecuteSqlRaw(sqlite
                ? """
                  CREATE TABLE "Taglines" (
                      "Id" INTEGER NOT NULL CONSTRAINT "PK_Taglines" PRIMARY KEY AUTOINCREMENT,
                      "Text" TEXT NOT NULL
                  );
                  """
                : """
                  CREATE TABLE [dbo].[Taglines] (
                      [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Taglines] PRIMARY KEY,
                      [Text] nvarchar(200) NOT NULL
                  );
                  """);
            created = true;
        }

        // Seed only when the table is new, so deleting every tagline doesn't bring the original back.
        if (created && !db.Taglines.Any())
        {
            db.Taglines.Add(new Tagline { Text = Original });
            db.SaveChanges();
        }
    }
}
