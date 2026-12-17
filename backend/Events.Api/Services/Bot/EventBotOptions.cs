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

    public InstagramOptions Instagram { get; set; } = new();
}

// "EventBot:Instagram". Keep the token out of appsettings: dotnet user-secrets locally, the INSTAGRAM_ACCESS_TOKEN
// GitHub secret for Azure (it becomes the app setting EventBot__Instagram__AccessToken).
public class InstagramOptions
{
    /// <summary>A Meta access token (best: a system user token that never expires). Secret. Empty = Instagram off.</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>The calendar's own Instagram professional account id; found from the token when empty.</summary>
    public string UserId { get; set; } = string.Empty;

    public string ApiVersion { get; set; } = "v25.0";

    /// <summary>Recent posts read per account on each check.</summary>
    public int PostsPerAccount { get; set; } = 25;

    /// <summary>Older posts are skipped.</summary>
    public int MaxPostAgeDays { get; set; } = 60;
}
