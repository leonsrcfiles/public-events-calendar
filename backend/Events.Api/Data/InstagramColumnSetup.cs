using Events.Api.Services.Bot;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Adds Locations.Instagram to databases made before it existed, on SQLite (local) and Azure SQL (there are no
// migrations yet), and fills it once from each location's public link when that link is an Instagram profile.
// Runs first in DatabaseStartup, before anything reads whole Locations rows.
public static class InstagramColumnSetup
{
    public static void Initialize(EventsDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();

        bool tableExists, columnExists;
        using (var cmd = conn.CreateCommand())
        {
            if (db.Database.IsSqlite())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Locations'";
                tableExists = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
                cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Locations') WHERE name = 'Instagram'";
                columnExists = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
            }
            else
            {
                cmd.CommandText = "SELECT CASE WHEN OBJECT_ID(N'dbo.Locations', N'U') IS NULL THEN 0 ELSE 1 END";
                tableExists = Convert.ToInt32(cmd.ExecuteScalar()) == 1;
                cmd.CommandText = "SELECT CASE WHEN COL_LENGTH(N'dbo.Locations', N'Instagram') IS NULL THEN 0 ELSE 1 END";
                columnExists = Convert.ToInt32(cmd.ExecuteScalar()) == 1;
            }
        }
        // A brand-new database gets the column from EnsureCreated; a missing table is made with it later.
        if (!tableExists || columnExists) return;

        db.Database.ExecuteSqlRaw(db.Database.IsSqlite()
            ? """ALTER TABLE "Locations" ADD COLUMN "Instagram" TEXT NOT NULL DEFAULT ''"""
            : "ALTER TABLE [dbo].[Locations] ADD [Instagram] nvarchar(30) NOT NULL CONSTRAINT [DF_Locations_Instagram] DEFAULT N''");

        // Most locations' public link is their Instagram profile: start from that.
        foreach (var l in db.Locations)
        {
            l.Instagram = InstagramHandle.FromProfileLink(l.Url);
        }
        db.SaveChanges();
    }
}
