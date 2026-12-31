namespace Events.Api.Models;

// A web page the event bot reads that isn't one place: a listing of events at many venues, like
// https://seattleareapunkshows.org/. Each event keeps its own venue. Admins manage them under Sources; visitors never
// see them (they aren't in the location filter).
public class Source
{
    public int Id { get; set; }

    // As the admin wrote it. Unique, ignoring upper/lower case.
    public required string Name { get; set; }

    // The page the bot reads.
    public string Url { get; set; } = string.Empty;

    // Categories added by themselves to events found there: listed names, comma-separated (like Location.Categories).
    public string Categories { get; set; } = string.Empty;
}
