using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

public class EventsDbContext(DbContextOptions<EventsDbContext> options) : DbContext(options)
{
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Neighborhood> Neighborhoods => Set<Neighborhood>();
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<Tagline> Taglines => Set<Tagline>();
    public DbSet<EventSuggestion> EventSuggestions => Set<EventSuggestion>();
    public DbSet<ProcessedPost> ProcessedPosts => Set<ProcessedPost>();
    public DbSet<BotRun> BotRuns => Set<BotRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var entity = modelBuilder.Entity<CalendarEvent>();
        entity.ToTable("Events");
        entity.HasKey(e => e.Id);
        entity.Property(e => e.Title).HasMaxLength(EventLimits.TitleMax).IsRequired();
        entity.Property(e => e.Description).HasMaxLength(EventLimits.DescriptionMax);
        entity.Property(e => e.Location).HasMaxLength(EventLimits.LocationMax);
        entity.Property(e => e.Category).HasMaxLength(EventLimits.CategoryMax);
        entity.Property(e => e.Categories).HasMaxLength(EventLimits.CategoriesMax);
        entity.Property(e => e.Color).HasMaxLength(7);
        entity.Property(e => e.Image).HasMaxLength(64);
        entity.Property(e => e.Link).HasMaxLength(EventLimits.UrlMax);
        entity.Property(e => e.Recurrence).HasMaxLength(Services.RecurrenceRule.MaxLength);
        entity.Property(e => e.ExcludedDates).HasMaxLength(EventLimits.ExcludedDatesMax);
        entity.HasIndex(e => e.Start);

        var category = modelBuilder.Entity<Category>();
        category.ToTable("Categories");
        category.HasKey(c => c.Id);
        category.Property(c => c.Name).HasMaxLength(EventLimits.CategoryMax).IsRequired();
        category.Property(c => c.Color).HasMaxLength(7).IsRequired();
        category.Property(c => c.GradientColor).HasMaxLength(7);
        category.Property(c => c.MiddleColor).HasMaxLength(7);
        category.Property(c => c.Keywords).HasMaxLength(Services.Bot.CategoryKeywords.MaxLength);
        category.Property(c => c.Group).HasMaxLength(EventLimits.CategoryGroupMax).IsRequired();
        category.HasIndex(c => c.Name).IsUnique();

        var location = modelBuilder.Entity<Location>();
        location.ToTable("Locations");
        location.HasKey(l => l.Id);
        location.Property(l => l.Name).HasMaxLength(EventLimits.LocationNameMax).IsRequired();
        location.Property(l => l.Address).HasMaxLength(EventLimits.LocationMax);
        location.Property(l => l.Url).HasMaxLength(EventLimits.UrlMax);
        location.Property(l => l.EventsUrl).HasMaxLength(EventLimits.UrlMax);
        location.Property(l => l.Instagram).HasMaxLength(Services.Bot.InstagramHandle.MaxLength);
        location.Property(l => l.Neighborhood).HasMaxLength(EventLimits.NeighborhoodMax).IsRequired();
        location.Property(l => l.Categories).HasMaxLength(EventLimits.CategoriesMax).IsRequired();
        location.Property(l => l.About).HasMaxLength(EventLimits.LocationAboutMax).IsRequired();

        var source = modelBuilder.Entity<Source>();
        source.ToTable("Sources");
        source.HasKey(s => s.Id);
        source.Property(s => s.Name).HasMaxLength(EventLimits.LocationNameMax).IsRequired();
        source.Property(s => s.Url).HasMaxLength(EventLimits.UrlMax).IsRequired();
        source.Property(s => s.Categories).HasMaxLength(EventLimits.CategoriesMax).IsRequired();

        var tagline = modelBuilder.Entity<Tagline>();
        tagline.ToTable("Taglines");
        tagline.HasKey(t => t.Id);
        tagline.Property(t => t.Text).HasMaxLength(EventLimits.TaglineMax).IsRequired();

        var neighborhood = modelBuilder.Entity<Neighborhood>();
        neighborhood.ToTable("Neighborhoods");
        neighborhood.HasKey(n => n.Id);
        neighborhood.Property(n => n.Name).HasMaxLength(EventLimits.NeighborhoodMax).IsRequired();
        neighborhood.HasIndex(n => n.Name).IsUnique();

        // Event bot (see Services/Bot). Older SQLite files get these tables from BotSetup.
        var suggestion = modelBuilder.Entity<EventSuggestion>();
        suggestion.ToTable("EventSuggestions");
        suggestion.HasKey(s => s.Id);
        suggestion.Property(s => s.Title).HasMaxLength(EventLimits.TitleMax).IsRequired();
        suggestion.Property(s => s.Description).HasMaxLength(EventLimits.DescriptionMax);
        suggestion.Property(s => s.Location).HasMaxLength(EventLimits.LocationMax);
        suggestion.Property(s => s.Category).HasMaxLength(EventLimits.CategoryMax);
        suggestion.Property(s => s.Image).HasMaxLength(64);
        suggestion.Property(s => s.ImageUrl).HasMaxLength(SuggestionBuilderLimits.ImageUrlMax);
        suggestion.Property(s => s.Recurrence).HasMaxLength(Services.RecurrenceRule.MaxLength);
        suggestion.Property(s => s.SourceUrl).HasMaxLength(EventLimits.UrlMax);
        suggestion.Property(s => s.SourceKey).HasMaxLength(200);
        suggestion.Property(s => s.Confidence).HasMaxLength(20);
        suggestion.Property(s => s.Notes).HasMaxLength(1000);
        suggestion.Property(s => s.Status).HasMaxLength(20);
        suggestion.HasIndex(s => s.Status);
        suggestion.HasIndex(s => s.Start);

        var processed = modelBuilder.Entity<ProcessedPost>();
        processed.ToTable("ProcessedPosts");
        processed.HasKey(p => p.Key);
        processed.Property(p => p.Key).HasMaxLength(200);

        var run = modelBuilder.Entity<BotRun>();
        run.ToTable("BotRuns");
        run.HasKey(r => r.Id);
        run.Property(r => r.Trigger).HasMaxLength(20);
        run.Property(r => r.Scope).HasMaxLength(EventLimits.LocationNameMax);
    }
}

public static class EventLimits
{
    public const int TitleMax = 200;
    public const int DescriptionMax = 4000;
    public const int LocationMax = 300;
    public const int CategoryMax = 50;
    public const int CategoryGroupMax = 40;
    // All of an event's category names, comma-separated (EventCategories.MaxPerEvent × CategoryMax, plus commas).
    public const int CategoriesMax = 700;
    public const int LocationNameMax = 100;
    public const int LocationAboutMax = 1000;
    public const int NeighborhoodMax = 60;
    public const int TaglineMax = 200;
    public const int UrlMax = 500;
    // Skipped dates of a repeating event: up to Series.MaxSkippedDates dates of 11 characters.
    public const int ExcludedDatesMax = 4000;

    // One spelling for every category name: trimmed, single spaces, uppercase.
    public static string NormalizeCategory(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToUpperInvariant();

    // Category group names keep the admin's capitalization; only spacing is tidied ('' = no group).
    public static string NormalizeGroup(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // Two group names are the same group when they match ignoring case and spacing.
    public static bool SameGroup(string? a, string? b) =>
        string.Equals(NormalizeGroup(a), NormalizeGroup(b), StringComparison.OrdinalIgnoreCase);

    // Location names keep the admin's capitalization; only spacing is tidied.
    public static string NormalizeLocation(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // Two location names are the same place when they match ignoring case and spacing.
    public static bool SameLocation(string? a, string? b) =>
        string.Equals(NormalizeLocation(a), NormalizeLocation(b), StringComparison.OrdinalIgnoreCase);

    // What locations are alphabetized by: the name without a leading "The" ("The Cuff" sorts under C).
    public static string LocationSortKey(string? name)
    {
        var key = NormalizeLocation(name);
        return key.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? key[4..] : key;
    }

    public static bool IsWebUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

public static class SuggestionBuilderLimits
{
    /// <summary>Longest flyer address remembered on a suggestion.</summary>
    public const int ImageUrlMax = 1000;
}
