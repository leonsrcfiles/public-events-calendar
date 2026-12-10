namespace Events.Api.Models;

// A version of an events page the bot has already read, so it isn't read (and paid for) twice.
public class ProcessedPost
{
    // "web:<hash of url + page text>", so a page is read again only when it changes.
    public required string Key { get; set; }
    public int? LocationId { get; set; }
    public int EventsFound { get; set; }
    public DateTime ProcessedUtc { get; set; }
}
