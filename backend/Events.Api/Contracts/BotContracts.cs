using System.ComponentModel.DataAnnotations;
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
    string EventLink)
{
    public static SuggestionResponse From(EventSuggestion s) =>
        new(s.Id, s.LocationId, s.Location, s.Title, s.Description, s.Category, s.Image, s.Start, s.End,
            s.SourceUrl, s.Confidence, s.Notes, s.Recurrence, SuggestionBuilder.EventLinkOf(s));
}

/// <summary>"Dismiss all": the suggestions the admin was looking at (only those, so ones a running check adds stay).</summary>
public record DismissManyRequest([Required, MaxLength(SuggestionLimits.MaxDismissAtOnce)] List<Guid> Ids);

public record DismissManyResponse(int Dismissed);

public static class SuggestionLimits
{
    public const int MaxDismissAtOnce = 1000;
}

/// <summary>Result of reading a pasted post: the new suggestions, plus how many were skipped and why.</summary>
public record PasteResponse(int Found, IEnumerable<SuggestionResponse> Added, int Duplicates, int OutOfRange);

/// <summary>Check one location (by id) or, when LocationId is null, all of them.</summary>
/// <param name="IncludeDismissed">Suggest again events the admin dismissed before (and re-read pages read before).</param>
public record BotRunRequest(int? LocationId, bool IncludeDismissed = false);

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
    bool ClaudeReady,
    bool DailyEnabled,
    int DailyRunHour,
    int Pending,
    BotRunResponse? LastRun);
