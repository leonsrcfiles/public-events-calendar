namespace Events.Api.Models;

// An event the bot found in a location's posts. It waits in "To review" until an admin adds it to the
// calendar (Approved) or dismisses it. Dismissed ones are kept so the bot doesn't suggest them again.
public class EventSuggestion
{
    public Guid Id { get; set; }

    // The location whose posts it came from (no foreign key, like events).
    public int? LocationId { get; set; }

    // The source it came from (see Source), when it wasn't a location's own page.
    public int? SourceId { get; set; }

    public string Location { get; set; } = string.Empty;

    public required string Title { get; set; }
    public string Description { get; set; } = string.Empty;

    // A listed category name, or empty.
    public string Category { get; set; } = string.Empty;

    // Flyer saved with EventImages, or empty.
    public string Image { get; set; } = string.Empty;

    // Where the bot downloaded the flyer from, or empty. A check that finds a different flyer address updates the
    // flyer (here while pending; on the calendar event once approved, unless the admin swapped it).
    public string ImageUrl { get; set; } = string.Empty;

    // Seattle wall-clock time, like CalendarEvent.
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }

    // The page didn't state a time, so Start's is a placeholder (see CalendarEvent.TimeUnknown).
    public bool TimeUnknown { get; set; }

    // Repeat rule when the event repeats (see Services/Recurrence.cs), or empty. Start is then the next date.
    public string Recurrence { get; set; } = string.Empty;

    // The events page it came from (empty for pasted posts).
    public string SourceUrl { get; set; } = string.Empty;
    public string SourceKey { get; set; } = string.Empty;

    // How sure the bot was ("high", "medium", "low") and what to double-check.
    public string Confidence { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    public string Status { get; set; } = SuggestionStatus.Pending;

    // The calendar event made from it, once approved.
    public Guid? EventId { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime? ReviewedUtc { get; set; }
}

public static class SuggestionStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Dismissed = "Dismissed";
    // Still pending when the event date passed.
    public const string Expired = "Expired";
}
