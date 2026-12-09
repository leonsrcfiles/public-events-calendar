using System.ComponentModel.DataAnnotations;

namespace Events.Api.Contracts;

// What a visitor sends from the Contact page.
public class ContactRequest
{
    [Required, StringLength(100, MinimumLength = 1)]
    public string? Name { get; set; }

    [Required, EmailAddress, StringLength(254)]
    public string? Email { get; set; }

    [StringLength(150)]
    public string? Subject { get; set; }

    [Required, StringLength(5000, MinimumLength = 10, ErrorMessage = "Please write a message of at least 10 characters.")]
    public string? Message { get; set; }

    // Honeypot: hidden from people, so only bots fill it in.
    public string? Website { get; set; }
}
