using Events.Api.Models;

namespace Events.Api.Data;

// Sample events for local development only. Not run in production.
public static class SeedData
{
    public static void Initialize(EventsDbContext db)
    {
        if (db.Events.Any())
        {
            return;
        }

        var now = DateTime.UtcNow;
        db.Events.AddRange(
            Create("Community Winter Market", new DateTime(2026, 12, 9, 10, 0, 0), "Community",
                "Explore local vendors, handmade gifts, and seasonal treats.", "Downtown Community Center", "#2563eb", now),
            Create("Holiday Volunteer Day", new DateTime(2026, 12, 12, 9, 0, 0), "Volunteer",
                "Help organize donations and support local families.", "Community Food Bank", "#059669", now),
            Create("Local Artists Showcase", new DateTime(2026, 12, 15, 18, 0, 0), "Arts",
                "An evening celebrating local artists and creative work.", "Arts & Culture Center", "#9333ea", now),
            Create("Neighborhood Run", new DateTime(2026, 12, 19, 8, 0, 0), "Fitness",
                "A casual community run. All fitness levels welcome.", "Riverside Park", "#ea580c", now),
            Create("Winter Craft Workshop", new DateTime(2026, 12, 21, 13, 0, 0), "Arts",
                "Learn seasonal crafting techniques with local instructors.", "Public Library", "#9333ea", now),
            Create("New Year Community Celebration", new DateTime(2026, 12, 31, 19, 0, 0), "Community",
                "Celebrate the end of the year with your community.", "Town Square", "#2563eb", now));

        db.SaveChanges();
    }

    private static CalendarEvent Create(string title, DateTime start, string category, string description,
        string location, string color, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Start = start,
        Category = category,
        Description = description,
        Location = location,
        Color = color,
        CreatedUtc = now,
        UpdatedUtc = now,
    };
}
