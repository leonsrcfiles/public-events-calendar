namespace Events.Api.Services.Bot;

// Config section "EventBot". Keep the API key out of appsettings: use dotnet user-secrets locally and
// an App Service setting / Key Vault in Azure (EventBot__Claude__ApiKey).
public class EventBotOptions
{
    public const string Section = "EventBot";

    /// <summary>Check every location's events page once a day.</summary>
    public bool DailyEnabled { get; set; } = true;

    /// <summary>Hour of the daily check, Seattle time (0-23).</summary>
    public int DailyRunHour { get; set; } = 7;

    /// <summary>Events further ahead than this are skipped.</summary>
    public int MaxDaysAhead { get; set; } = 180;

    /// <summary>Images per events page sent to Claude (pasted posts send every pasted image, up to 4).</summary>
    public int MaxImagesPerPage { get; set; } = 4;

    public ClaudeOptions Claude { get; set; } = new();
}

public class ClaudeOptions
{
    /// <summary>Anthropic API key (console.anthropic.com). Secret.</summary>
    public string ApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = "claude-sonnet-5-5";

    public int MaxTokens { get; set; } = 8000;
}
