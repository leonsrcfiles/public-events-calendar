namespace Events.Api.Models;

// A place (or event series) admins manage in the admin portal. Events refer to a location by its name.
public class Location
{
    public int Id { get; set; }

    // As the admin wrote it, e.g. "KREMWERK". Unique, ignoring upper/lower case.
    public required string Name { get; set; }

    // Optional street address.
    public string Address { get; set; } = string.Empty;

    // Where its events are posted (Instagram, website...), or empty.
    public string Url { get; set; } = string.Empty;

    // A web page listing its upcoming events (its website's calendar, a ticket page...), or empty.
    // The event bot reads this page.
    public string EventsUrl { get; set; } = string.Empty;

    // Its Instagram account name (lowercase, no "@"), or empty. The event bot reads its recent posts through
    // Instagram's Business Discovery API (only business/creator accounts that aren't age-restricted).
    public string Instagram { get; set; } = string.Empty;

    // The neighborhood it's in, by name (one of the Neighborhoods list), or empty. Not shown to visitors yet.
    public string Neighborhood { get; set; } = string.Empty;

    // Categories the event form adds by itself when an event is at this location: names from the category list,
    // comma-separated (like CalendarEvent.Categories), or empty. Admins can take them off an event.
    public string Categories { get; set; } = string.Empty;
}
