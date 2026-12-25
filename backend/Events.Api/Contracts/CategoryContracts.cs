using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services.Bot;

namespace Events.Api.Contracts;

public record CategoryResponse(int Id, string Name, string Color, string? GradientColor, int SortOrder, string Keywords, string Group, string? MiddleColor)
{
    public static CategoryResponse From(Category c) =>
        new(c.Id, c.Name, c.Color, c.GradientColor, c.SortOrder, c.Keywords, c.Group, c.GradientColor is null ? null : c.MiddleColor);
}

public class CategoryRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.CategoryMax, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [Required, RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Color must be a hex value like #2563eb.")]
    public string Color { get; set; } = "#ffffff";

    // Optional: leave empty for a single color, or give a second color for a gradient.
    [RegularExpression("^(#[0-9a-fA-F]{6})?$", ErrorMessage = "Gradient color must be a hex value like #2563eb.")]
    public string? GradientColor { get; set; }

    // Comma-separated words the event bot looks for in found events (optional).
    [StringLength(CategoryKeywords.MaxLength)]
    public string? Keywords { get; set; }

    public string NormalizedKeywords => CategoryKeywords.Normalize(Keywords);

    // The group it's shown under ('' = none). Older clients don't send it: null keeps the saved group.
    [StringLength(EventLimits.CategoryGroupMax)]
    public string? Group { get; set; }

    // Lowercase hex, or null when there's no gradient.
    public string? NormalizedGradientColor =>
        string.IsNullOrWhiteSpace(GradientColor) ? null : GradientColor.Trim().ToLowerInvariant();

    // Optional middle color of a three-color gradient. Older clients don't send it (null keeps the saved one);
    // '' takes it away.
    [RegularExpression("^(#[0-9a-fA-F]{6})?$", ErrorMessage = "Middle color must be a hex value like #2563eb.")]
    public string? MiddleColor { get; set; }

    // The middle color to save, given the one saved now: none without a gradient.
    public string? MiddleColorToSave(string? saved) =>
        NormalizedGradientColor is null ? null
        : MiddleColor is null ? saved
        : MiddleColor.Trim().Length == 0 ? null
        : MiddleColor.Trim().ToLowerInvariant();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            yield return new ValidationResult("Name is required.", [nameof(Name)]);
        }

        // Events store their categories comma-separated.
        if (Name.Contains(','))
        {
            yield return new ValidationResult("Category names can't contain commas.", [nameof(Name)]);
        }
    }
}

// Rename a group on all its categories (To = '' takes them all out of the group).
public class CategoryGroupRenameRequest
{
    [Required(AllowEmptyStrings = true), StringLength(EventLimits.CategoryGroupMax)]
    public string From { get; set; } = string.Empty;

    [StringLength(EventLimits.CategoryGroupMax)]
    public string To { get; set; } = string.Empty;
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
