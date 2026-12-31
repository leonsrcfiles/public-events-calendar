using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;

namespace Events.Api.Contracts;

public record SourceResponse(int Id, string Name, string Url, IReadOnlyList<string> Categories)
{
    public static SourceResponse From(Source s) => new(s.Id, s.Name, s.Url, EventCategories.Parse(s.Categories));
}

public class SourceRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.LocationNameMax, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(EventLimits.UrlMax, MinimumLength = 1)]
    public string Url { get; set; } = string.Empty;

    // Categories to add by themselves to events found there, from the category list.
    public List<string>? Categories { get; set; }

    // Spacing tidied, capitalization kept (same rule as location names).
    public string NormalizedName => EventLimits.NormalizeLocation(Name);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (NormalizedName.Length == 0)
        {
            yield return new ValidationResult("Name is required.", [nameof(Name)]);
        }

        if (!EventLimits.IsWebUrl(Url.Trim()))
        {
            yield return new ValidationResult("The page must be a web address starting with http:// or https://.", [nameof(Url)]);
        }

        if (Categories is not null && Categories.Count > EventCategories.MaxPerEvent)
        {
            yield return new ValidationResult($"A source can have up to {EventCategories.MaxPerEvent} categories.", [nameof(Categories)]);
        }
    }
}
