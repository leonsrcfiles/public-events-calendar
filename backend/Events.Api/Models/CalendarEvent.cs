namespace Events.Api.Models;

public class CalendarEvent
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;

    // File name of an uploaded image or GIF (see Services/EventImages.cs), or empty.
    public string Image { get; set; } = string.Empty;

    // Local Seattle wall-clock time (no UTC offset), e.g. 2026-12-09T19:00:00
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }

    // Hex color such as #2563eb
    public string Color { get; set; } = "#2563eb";

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
