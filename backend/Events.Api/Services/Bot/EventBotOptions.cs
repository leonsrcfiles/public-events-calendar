namespace Events.Api.Services.Bot;

// Config section "EventBot".
public class EventBotOptions
{
    public const string Section = "EventBot";

    /// <summary>Check every location's events page once a day.</summary>
    public bool DailyEnabled { get; set; } = false;

    /// <summary>Hour of the daily check, Seattle time (0-23).</summary>
    public int DailyRunHour { get; set; } = 7;

    /// <summary>Events further ahead than this are skipped.</summary>
    public int MaxDaysAhead { get; set; } = 90;

}
