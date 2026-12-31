namespace Events.Api.Services.Bot;

/// <summary>An image that came with the events found (no longer used: every reader downloads flyers by address).</summary>
public record PostImage(byte[] Bytes, string MediaType);

/// <summary>An event one of the bot's readers found on an events page. Start/End are Seattle wall-clock times.</summary>
/// <param name="Venue">Where it happens: a listed location's name when it matches one, else as written, or empty.</param>
/// <param name="ImageNumber">Which of the accompanying images is this event's flyer (1-based), or 0. Always 0 now.</param>
/// <param name="ImageUrl">Flyer to download, or empty.</param>
/// <param name="Link">The event's own page, or empty.</param>
/// <param name="Recurrence">Repeat rule (see Services/Recurrence.cs) when the event repeats, or empty.</param>
/// <param name="SeparateDates">
/// Each date is signed up for on its own page (classes), so steady dates aren't folded into one repeating event.
/// </param>
public record FoundEvent(
    string Title,
    string Venue,
    DateTime Start,
    DateTime? End,
    bool TimeStated,
    string Category,
    string Description,
    int ImageNumber,
    string Confidence,
    string Notes,
    string ImageUrl = "",
    string Link = "",
    string Recurrence = "",
    bool SeparateDates = false);
