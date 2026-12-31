namespace Events.Api.Models;

public class CalendarEvent
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    // The color category: it paints the event on the calendar.
    public string Category { get; set; } = string.Empty;

    // All the event's categories, comma-separated, color category first, e.g. "DRAG,DANCE" (see Data/EventCategories.cs).
    // Empty on events saved before an event could have several: then Category is the only one.
    public string Categories { get; set; } = string.Empty;

    // File name of an uploaded image or GIF (see Services/EventImages.cs), or empty.
    public string Image { get; set; } = string.Empty;

    // The event's own web page (tickets, Partiful, the venue's page for it), or empty. Shown as "More info".
    public string Link { get; set; } = string.Empty;

    // Local Seattle wall-clock time (no UTC offset), e.g. 2026-12-09T19:00:00
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }

    // The start time isn't known (it's only on the flyer, say): Start's time is a 9 PM placeholder that visitors don't see.
    public bool TimeUnknown { get; set; }

    // How the event repeats (see Services/Recurrence.cs), e.g. FREQ=WEEKLY;BYDAY=TH, or empty for a one-off.
    // Start/End are then the first date's times.
    public string Recurrence { get; set; } = string.Empty;

    // Dates a repeating event skips, as "2026-12-25,2027-01-01".
    public string ExcludedDates { get; set; } = string.Empty;

    // Hex color such as #2563eb
    public string Color { get; set; } = "#2563eb";

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
