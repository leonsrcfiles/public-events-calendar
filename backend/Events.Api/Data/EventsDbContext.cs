using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

public class EventsDbContext(DbContextOptions<EventsDbContext> options) : DbContext(options)
{
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();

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
        entity.HasIndex(e => e.Start);
    }
}

public static class EventLimits
{
    public const int TitleMax = 200;
    public const int DescriptionMax = 4000;
    public const int LocationMax = 300;
    public const int CategoryMax = 50;
}
