using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;

namespace Events.Api.Contracts;

public record LocationResponse(int Id, string Name, string Address, string Url, string EventsUrl, string Instagram, string Neighborhood,
    IReadOnlyList<string> Categories, string About)
{
    public static LocationResponse From(Location l) =>
        new(l.Id, l.Name, l.Address, l.Url, l.EventsUrl, l.Instagram, l.Neighborhood, EventCategories.Parse(l.Categories), l.About);
}

public class LocationRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.LocationNameMax, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [StringLength(EventLimits.LocationMax)]
    public string? Address { get; set; }

    // Optional link to where the location posts its events. Must be http(s), since it's shown as a link.
    [StringLength(EventLimits.UrlMax)]
    public string? Url { get; set; }

    // Optional web page the event bot reads for upcoming events.
    [StringLength(EventLimits.UrlMax)]
    public string? EventsUrl { get; set; }

    // Optional Instagram account the event bot reads ("ponyseattle", "@ponyseattle" or its profile link).
    [StringLength(EventLimits.UrlMax)]
    public string? Instagram { get; set; }

    // Optional neighborhood, one of the Neighborhoods list ('' = none). Older clients don't send it: null keeps it.
    [StringLength(EventLimits.NeighborhoodMax)]
    public string? Neighborhood { get; set; }

    // Categories to add by themselves to events here, from the category list (empty = none). Older clients don't
    // send them: null keeps the saved ones.
    public List<string>? Categories { get; set; }

    // Optional text about it, shown to visitors ('' = none). Older clients don't send it: null keeps the saved one.
    [StringLength(EventLimits.LocationAboutMax)]
    public string? About { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            yield return new ValidationResult("Name is required.", [nameof(Name)]);
        }

        if (!string.IsNullOrWhiteSpace(Url) && !EventLimits.IsWebUrl(Url.Trim()))
        {
            yield return new ValidationResult("Link must be a web address starting with http:// or https://.", [nameof(Url)]);
        }

        if (!string.IsNullOrWhiteSpace(EventsUrl) && !EventLimits.IsWebUrl(EventsUrl.Trim()))
        {
            yield return new ValidationResult("Events page must be a web address starting with http:// or https://.", [nameof(EventsUrl)]);
        }

        if (Services.Bot.InstagramHandle.Normalize(Instagram) is null)
        {
            yield return new ValidationResult("Instagram must be an account name like ponyseattle (or its instagram.com link).", [nameof(Instagram)]);
        }

        if (Categories is not null && Categories.Count > EventCategories.MaxPerEvent)
        {
            yield return new ValidationResult($"A location can have up to {EventCategories.MaxPerEvent} categories.", [nameof(Categories)]);
        }
    }

    public void ApplyTo(Location l)
    {
        l.Name = EventLimits.NormalizeLocation(Name);
        l.Address = Address?.Trim() ?? string.Empty;
        l.Url = Url?.Trim() ?? string.Empty;
        l.EventsUrl = EventsUrl?.Trim() ?? string.Empty;
        l.Instagram = Services.Bot.InstagramHandle.Normalize(Instagram) ?? string.Empty;
        if (About is not null) l.About = About.ReplaceLineEndings("\n").Trim();
    }
}

// Move every event at From (a listed location or any other text, like "Massive club") to location Into.
public class LocationMergeRequest
{
    [Required, StringLength(EventLimits.LocationMax, MinimumLength = 1)]
    public string From { get; set; } = string.Empty;

    [Required]
    public int? Into { get; set; }
}
