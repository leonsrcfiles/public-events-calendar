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
    string Image,
    DateTime Start,
    DateTime? End,
    string Color)
{
    public static EventResponse From(CalendarEvent e) =>
        new(e.Id, e.Title, e.Description, e.Location, e.Category, e.Image, e.Start, e.End, e.Color);
}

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

    [StringLength(EventLimits.CategoryMax)]
    public string? Category { get; set; }

    // Name returned by POST /api/images, or empty for no image.
    public string? Image { get; set; }

    [Required]
    public DateTime? Start { get; set; }

    public DateTime? End { get; set; }

    [RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Color must be a hex value like #2563eb.")]
    public string? Color { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Title))
        {
            yield return new ValidationResult("Title is required.", [nameof(Title)]);
        }

        if (Start is not null && End is not null && End < Start)
        {
            yield return new ValidationResult("End must be after start.", [nameof(End)]);
        }

        if (!string.IsNullOrEmpty(Image) && !EventImages.IsValidName(Image))
        {
            yield return new ValidationResult("Image isn't a valid uploaded image.", [nameof(Image)]);
        }
    }

    public void ApplyTo(CalendarEvent e)
    {
        e.Title = Title.Trim();
        e.Description = Description?.Trim() ?? string.Empty;
        e.Location = Location?.Trim() ?? string.Empty;
        e.Category = EventLimits.NormalizeCategory(Category);
        e.Image = Image ?? string.Empty;
        // Store as wall-clock time; drop any offset/kind the client sent.
        e.Start = DateTime.SpecifyKind(Start!.Value, DateTimeKind.Unspecified);
        e.End = End is null ? null : DateTime.SpecifyKind(End.Value, DateTimeKind.Unspecified);
        e.Color = string.IsNullOrWhiteSpace(Color) ? "#2563eb" : Color.ToLowerInvariant();
    }
}
