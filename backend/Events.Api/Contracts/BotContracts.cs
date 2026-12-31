using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services.Bot;

namespace Events.Api.Contracts;

public record SuggestionResponse(
    Guid Id,
    int? LocationId,
    string Location,
    string Title,
    string Description,
    string Category,
    string Image,
    DateTime Start,
    DateTime? End,
    string SourceUrl,
    string Confidence,
    string Notes,
    string Recurrence,
    string EventLink,
    string Source,
    IReadOnlyList<string> SourceCategories,
    bool TimeUnknown)
{
    /// <param name="source">The source it came from (Source), if it wasn't a location's page and is still listed.</param>
    public static SuggestionResponse From(EventSuggestion s, Source? source) =>
        new(s.Id, s.LocationId, s.Location, s.Title, s.Description, s.Category, s.Image, s.Start, s.End,
            s.SourceUrl, s.Confidence, s.Notes, s.Recurrence, SuggestionBuilder.EventLinkOf(s),
            source?.Name ?? string.Empty, EventCategories.Parse(source?.Categories), s.TimeUnknown);
}

/// <summary>"Dismiss all": the suggestions the admin was looking at (only those, so ones a running check adds stay).</summary>
public record DismissManyRequest([Required, MaxLength(SuggestionLimits.MaxDismissAtOnce)] List<Guid> Ids);

public record DismissManyResponse(int Dismissed);

/// <summary>"Add all": the suggestions the admin was looking at, added as they are.</summary>
public record ApproveManyRequest([Required, MaxLength(SuggestionLimits.MaxApproveAtOnce)] List<Guid> Ids);

/// <param name="Events">The new calendar events.</param>
public record ApproveManyResponse(IReadOnlyList<EventResponse> Events);

public static class SuggestionLimits
{
    public const int MaxDismissAtOnce = 1000;
    public const int MaxApproveAtOnce = 500;
}

/// <summary>Check one location or one source (by id), or everything when both are null.</summary>
/// <param name="IncludeDismissed">Suggest again events the admin dismissed before.</param>
public record BotRunRequest(int? LocationId, bool IncludeDismissed = false, int? SourceId = null);

public record BotRunResponse(
    int Id,
    string Trigger,
    string Scope,
    DateTime StartedUtc,
    DateTime? FinishedUtc,
    int PostsRead,
    int EventsFound,
    int Errors,
    string Log)
{
    // SQLite hands times back without a kind; mark them UTC so the JSON ends in "Z".
    public static BotRunResponse From(BotRun r) =>
        new(r.Id, r.Trigger, r.Scope, Utc(r.StartedUtc), r.FinishedUtc is { } f ? Utc(f) : null,
            r.PostsRead, r.EventsFound, r.Errors, r.Log);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

public record BotStatusResponse(
    bool Running,
    bool InstagramReady,
    bool DailyEnabled,
    int DailyRunHour,
    int Pending,
    BotRunResponse? LastRun);
