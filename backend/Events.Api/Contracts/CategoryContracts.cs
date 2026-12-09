using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;

namespace Events.Api.Contracts;

public record CategoryResponse(int Id, string Name, string Color, int SortOrder)
{
    public static CategoryResponse From(Category c) => new(c.Id, c.Name, c.Color, c.SortOrder);
}

public class CategoryRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.CategoryMax, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [Required, RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Color must be a hex value like #2563eb.")]
    public string Color { get; set; } = "#ffffff";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            yield return new ValidationResult("Name is required.", [nameof(Name)]);
        }
    }
}

// Every category id, in the new display order.
public class CategoryOrderRequest
{
    [Required]
    public List<int> Ids { get; set; } = [];
}

// Move every event tagged From (a listed category or a stray name like "ARTS") into category Into.
public class CategoryMergeRequest
{
    [Required, StringLength(EventLimits.CategoryMax, MinimumLength = 1)]
    public string From { get; set; } = string.Empty;

    [Required]
    public int? Into { get; set; }
}
