using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;

namespace Events.Api.Contracts;

public record NeighborhoodResponse(int Id, string Name)
{
    public static NeighborhoodResponse From(Neighborhood n) => new(n.Id, n.Name);
}

public class NeighborhoodRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.NeighborhoodMax, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    // Spacing tidied, capitalization kept (same rule as location names).
    public string NormalizedName => EventLimits.NormalizeLocation(Name);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (NormalizedName.Length == 0)
        {
            yield return new ValidationResult("Name is required.", [nameof(Name)]);
        }
    }
}
