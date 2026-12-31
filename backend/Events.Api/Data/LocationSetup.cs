using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// Runs at startup, in every environment.
public static class LocationSetup
{
    // The starting list, from docs/sources.txt. After the first run, admins manage locations in the admin portal.
    private static readonly (string Name, string Url)[] Defaults =
    [
        ("KREMWERK", "https://www.instagram.com/kremwerk/"),
        ("MASSIVE", "https://www.instagram.com/massive__club/"),
        ("IMPACT EVENTS", "https://www.instagram.com/impact.seattle/"),
        ("THE CUFF", "https://www.instagram.com/thecuffcomplex/"),
        ("TRANS NIGHT AT LINDAS", "https://www.instagram.com/transnightsea/"),
        ("THE MERCURY", "https://www.instagram.com/hatefulcoma/"),
        ("DIESEL", "https://www.instagram.com/dieselseattle/"),
        ("PONY", "https://www.instagram.com/ponyseattle/"),
        ("THE EAGLE", "http://www.seattleeagle.com/Events.html"),
    ];

    // Events pages the event bot reads, by location name. Filled in once, when the EventsUrl column is
    // added (or for the starting list). Admins change them under Locations.
    // Kremwerk and Pony to start. Other pages found: MASSIVE https://www.massive.club/calendar,
    // THE CUFF https://cuffcomplex.com/events, THE EAGLE http://www.seattleeagle.com/Events.html
    // (add them under Locations when ready).
    private static readonly Dictionary<string, string> DefaultEventsPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KREMWERK"] = "https://www.kremwerk.com/upcoming",
        ["PONY"] = "https://www.ponyseattle.com/",
    };

    /// <param name="databaseCreated">True when EnsureCreated just made a new database.</param>
    public static void Initialize(EventsDbContext db, bool databaseCreated)
    {
        var tableCreated = EnsureTable(db);
        var eventsUrlAdded = EnsureEventsUrlColumn(db);
        // A Locations table made just now (old SQLite file) needs the Neighborhood and Categories columns before it's read.
        if (tableCreated) NeighborhoodSetup.Initialize(db);

        // Seed only when the table is new, so deleting every location doesn't bring the defaults back.
        if ((databaseCreated || tableCreated) && !db.Locations.Any())
        {
            db.Locations.AddRange(Defaults.Select(d => new Location
            {
                Name = d.Name,
                Url = d.Url,
                EventsUrl = DefaultEventsPages.GetValueOrDefault(d.Name, string.Empty),
                Instagram = Services.Bot.InstagramHandle.FromProfileLink(d.Url),
            }));
            db.SaveChanges();
        }
        else if (eventsUrlAdded)
        {
            foreach (var l in db.Locations)
            {
                var match = DefaultEventsPages.FirstOrDefault(p => EventLimits.SameLocation(p.Key, l.Name));
                if (match.Value is not null) l.EventsUrl = match.Value;
            }
            db.SaveChanges();
        }

        // Events typed in before the list existed may say "Massive" or "massive ": use the listed spelling.
        var locations = db.Locations.AsNoTracking().ToList();
        foreach (var e in db.Events.Where(x => x.Location != ""))
        {
            var match = locations.FirstOrDefault(l => EventLimits.SameLocation(l.Name, e.Location));
            if (match is not null && e.Location != match.Name) e.Location = match.Name;
        }
        db.SaveChanges();
    }

    // Older SQLite files don't have the EventsUrl column yet. Returns true if it was just added.
    private static bool EnsureEventsUrlColumn(EventsDbContext db)
    {
        if (!db.Database.IsSqlite()) return false;

        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Locations') WHERE name = 'EventsUrl'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return false;
        }

        db.Database.ExecuteSqlRaw("""ALTER TABLE "Locations" ADD COLUMN "EventsUrl" TEXT NOT NULL DEFAULT ''""");
        return true;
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
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Locations'";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return false;
        }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE "Locations" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Locations" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Address" TEXT NOT NULL DEFAULT '',
                "Url" TEXT NOT NULL DEFAULT ''
            );
            """);
        return true;
    }
}
