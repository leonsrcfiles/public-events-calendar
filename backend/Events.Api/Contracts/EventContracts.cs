using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services;

namespace Events.Api.Contracts;

public record EventResponse(
    Guid Id,
    string Title,
    string Description,
    string Location,
    string Category,
    IReadOnlyList<string> Categories,
    string Image,
    string Link,
    DateTime Start,
    DateTime? End,
    string Color,
    string Recurrence,
    IReadOnlyList<string> ExcludedDates,
    bool TimeUnknown)
{
    public static EventResponse From(CalendarEvent e) =>
        new(e.Id, e.Title, e.Description, e.Location, e.Category, EventCategories.Of(e), e.Image, e.Link, e.Start, e.End, e.Color,
            e.Recurrence, Series.ParseDates(e.ExcludedDates).Select(Series.FormatDate).ToList(), e.TimeUnknown);
}

/// <summary>A date of a repeating event, as YYYY-MM-DD.</summary>
public record OccurrenceRequest([Required] string Date);

/// <summary>
/// After one date of a repeating event was changed on its own: the series (now skipping it, or null when that was
/// its last date and it was removed) and the new event.
/// </summary>
public record DetachResponse(EventResponse? Series, EventResponse Event);

// What an admin sends to create or update an event. Only these fields can be set
// by a client, so ids and timestamps can't be overwritten.
public class EventRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.TitleMax, MinimumLength = 1)]
    public string Title { get; set; } = string.Empty;

    [StringLength(EventLimits.DescriptionMax)]
    public string? Description { get; set; }

    [StringLength(EventLimits.LocationMax)]
    public string? Location { get; set; }

    // The color category (paints the event). Empty: the first of Categories is used.
    [StringLength(EventLimits.CategoryMax)]
    public string? Category { get; set; }

    // All the event's categories. Leave out (older clients, the bot) to use just Category.
    public List<string>? Categories { get; set; }

    // Name returned by POST /api/images, or empty for no image.
    public string? Image { get; set; }

    // The event's own web page, or empty. Must be http(s) since it's shown as a link.
    [StringLength(EventLimits.UrlMax)]
    public string? Link { get; set; }

    [Required]
    public DateTime? Start { get; set; }

    public DateTime? End { get; set; }

    // The start time isn't known; Start's time is then only a placeholder. Older clients don't send it: null keeps it.
    public bool? TimeUnknown { get; set; }

    [RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Color must be a hex value like #2563eb.")]
    public string? Color { get; set; }

    // How the event repeats, e.g. FREQ=WEEKLY;BYDAY=TH (see Services/Recurrence.cs), or empty for a one-off.
    [StringLength(RecurrenceRule.MaxLength)]
    public string? Recurrence { get; set; }

    // Dates a repeating event skips, as YYYY-MM-DD.
    public List<string>? ExcludedDates { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Title))
        {
            yield return new ValidationResult("Title is required.", [nameof(Title)]);
        }

        if (Categories is not null)
        {
            if (Categories.Count > EventCategories.MaxPerEvent)
            {
                yield return new ValidationResult($"An event can have up to {EventCategories.MaxPerEvent} categories.", [nameof(Categories)]);
            }
            if (Categories.Any(c => (c ?? string.Empty).Length > EventLimits.CategoryMax || (c ?? string.Empty).Contains(',')))
            {
                yield return new ValidationResult("One of the categories isn't a valid category name.", [nameof(Categories)]);
            }
        }

        if (Start is not null && End is not null && End < Start)
        {
            yield return new ValidationResult("End must be after start.", [nameof(End)]);
        }

        if (!string.IsNullOrEmpty(Image) && !EventImages.IsValidName(Image))
        {
            yield return new ValidationResult("Image isn't a valid uploaded image.", [nameof(Image)]);
        }

        if (!string.IsNullOrWhiteSpace(Link) && !EventLimits.IsWebUrl(Link.Trim()))
        {
            yield return new ValidationResult("The link must start with http:// or https://.", [nameof(Link)]);
        }

        if (!string.IsNullOrWhiteSpace(Recurrence))
        {
            if (!RecurrenceRule.TryParse(Recurrence, out var rule, out var error))
            {
                yield return new ValidationResult(error, [nameof(Recurrence)]);
            }
            else if (Start is not null)
            {
                var first = DateOnly.FromDateTime(Start.Value);
                rule = rule.ForStart(first);
                if (rule.Until is { } until && until < first)
                {
                    yield return new ValidationResult("The repeat ends before the event starts.", [nameof(Recurrence)]);
                }
                else if (rule.FirstOnOrAfter(first, first) is null)
                {
                    yield return new ValidationResult("This repeat has no dates. Check the days and the end.", [nameof(Recurrence)]);
                }
            }
        }

        if (ExcludedDates is { Count: > 0 })
        {
            if (ExcludedDates.Count > Series.MaxSkippedDates)
            {
                yield return new ValidationResult($"Up to {Series.MaxSkippedDates} dates can be skipped.", [nameof(ExcludedDates)]);
            }
            if (ExcludedDates.Any(d => !Series.TryParseDate(d, out _)))
            {
                yield return new ValidationResult("Skipped dates must look like 2026-12-25.", [nameof(ExcludedDates)]);
            }
        }
    }

    public void ApplyTo(CalendarEvent e)
    {
        e.Title = Title.Trim();
        e.Description = Description?.Trim() ?? string.Empty;
        e.Location = Location?.Trim() ?? string.Empty;
        EventCategories.Set(e, Category, Categories ?? new List<string>());
        e.Image = Image ?? string.Empty;
        e.Link = Link?.Trim() ?? string.Empty;
        // Store as wall-clock time; drop any offset/kind the client sent.
        e.Start = DateTime.SpecifyKind(Start!.Value, DateTimeKind.Unspecified);
        e.End = End is null ? null : DateTime.SpecifyKind(End.Value, DateTimeKind.Unspecified);
        e.TimeUnknown = TimeUnknown ?? e.TimeUnknown;
        if (e.TimeUnknown) e.End = null;
        e.Color = string.IsNullOrWhiteSpace(Color) ? "#2563eb" : Color.ToLowerInvariant();
        ApplyRepeat(e);
    }

    // Stores the rule in one spelling and makes the start the first date of the series (so "every Thursday"
    // starting on a Tuesday starts that Thursday). Skipped dates before the start are dropped.
    private void ApplyRepeat(CalendarEvent e)
    {
        e.Recurrence = string.Empty;
        e.ExcludedDates = string.Empty;
        if (string.IsNullOrWhiteSpace(Recurrence) || !RecurrenceRule.TryParse(Recurrence, out var rule, out _)) return;

        var start = e.Start;
        var end = e.End;
        var text = rule.ForStart(DateOnly.FromDateTime(start)).ToString();
        // A skipped first date moves the start on to the next date that isn't skipped.
        var skipped = Series.FormatDates(Series.ParseDates(ExcludedDates));
        if (!Series.TryMoveTo(DateOnly.FromDateTime(start), ref start, ref end, ref text, skipped)) return;

        e.Start = start;
        e.End = end;
        e.Recurrence = text;
        var first = DateOnly.FromDateTime(start);
        e.ExcludedDates = Series.FormatDates(Series.ParseDates(skipped).Where(d => d > first));
    }
}
