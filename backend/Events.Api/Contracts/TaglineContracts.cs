using System.ComponentModel.DataAnnotations;
using Events.Api.Data;
using Events.Api.Models;

namespace Events.Api.Contracts;

public record TaglineResponse(int Id, string Text)
{
    public static TaglineResponse From(Tagline t) => new(t.Id, t.Text);
}

public class TaglineRequest : IValidatableObject
{
    [Required, StringLength(EventLimits.TaglineMax, MinimumLength = 1)]
    public string Text { get; set; } = string.Empty;

    // Trimmed, single spaces, on one line.
    public string NormalizedText =>
        string.Join(' ', Text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (NormalizedText.Length == 0)
        {
            yield return new ValidationResult("A tagline needs some text.", [nameof(Text)]);
        }
    }
}
