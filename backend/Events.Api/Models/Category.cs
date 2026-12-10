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

    // Position in the filter bar (lowest first).
    public int SortOrder { get; set; }

    // Words the event bot looks for in a found event's title and description, e.g. "drag, drag king, queen".
    // Stored lowercase, comma-separated (see Services/Bot/CategoryKeywords.cs).
    public string Keywords { get; set; } = string.Empty;
}
