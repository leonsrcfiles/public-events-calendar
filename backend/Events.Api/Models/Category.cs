namespace Events.Api.Models;

// A category admins manage in the admin portal. Events refer to a category by its name.
public class Category
{
    public int Id { get; set; }

    // Stored in UPPERCASE so "Art", "art" and "ART" are the same category.
    public required string Name { get; set; }

    // Default color for events in this category, e.g. #9333ea
    public string Color { get; set; } = "#ffffff";

    // Optional second color. When set, events in this category show a gradient from Color to GradientColor.
    public string? GradientColor { get; set; }

    // Optional color in the middle of the gradient (Color → MiddleColor → GradientColor). Only used with a GradientColor.
    public string? MiddleColor { get; set; }

    // Position in the filter bar (lowest first).
    public int SortOrder { get; set; }

    // The group it's shown under in the filter bar, e.g. "Who it's for" ('' = no group). One group per category;
    // groups appear in the order of their first category. Spacing tidied, capitalization kept (EventLimits.NormalizeGroup).
    public string Group { get; set; } = string.Empty;

    // Words the event bot looks for in a found event's title and description, e.g. "drag, drag king, queen".
    // Stored lowercase, comma-separated (see Services/Bot/CategoryKeywords.cs).
    public string Keywords { get; set; } = string.Empty;
}
