namespace Events.Api.Models;

// One run of the event bot, shown in the admin "To review" panel.
public class BotRun
{
    public int Id { get; set; }

    // "daily" or "manual"
    public string Trigger { get; set; } = string.Empty;

    // "All locations" or one location's name.
    public string Scope { get; set; } = string.Empty;

    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public int PostsRead { get; set; }
    public int EventsFound { get; set; }
    public int Errors { get; set; }

    // One line per location: what was read and found, or what went wrong.
    public string Log { get; set; } = string.Empty;
}
