using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

public class EventsDbContext(DbContextOptions<EventsDbContext> options) : DbContext(options)
{
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();
    public DbSet<Category> Categories => Set<Category>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var entity = modelBuilder.Entity<CalendarEvent>();
        entity.ToTable("Events");
        entity.HasKey(e => e.Id);
        entity.Property(e => e.Title).HasMaxLength(EventLimits.TitleMax).IsRequired();
        entity.Property(e => e.Description).HasMaxLength(EventLimits.DescriptionMax);
        entity.Property(e => e.Location).HasMaxLength(EventLimits.LocationMax);
        entity.Property(e => e.Category).HasMaxLength(EventLimits.CategoryMax);
        entity.Property(e => e.Color).HasMaxLength(7);
        entity.Property(e => e.Image).HasMaxLength(64);
        entity.HasIndex(e => e.Start);

        var category = modelBuilder.Entity<Category>();
        category.ToTable("Categories");
        category.HasKey(c => c.Id);
        category.Property(c => c.Name).HasMaxLength(EventLimits.CategoryMax).IsRequired();
        category.Property(c => c.Color).HasMaxLength(7).IsRequired();
        category.Property(c => c.GradientColor).HasMaxLength(7);
        category.HasIndex(c => c.Name).IsUnique();
    }
}

public static class EventLimits
{
    public const int TitleMax = 200;
    public const int DescriptionMax = 4000;
    public const int LocationMax = 300;
    public const int CategoryMax = 50;

    // One spelling for every category name: trimmed, single spaces, uppercase.
    public static string NormalizeCategory(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToUpperInvariant();
}
