using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace Events.Api.Services;

public class EmailOptions
{
    public const string Section = "Email";

    /// <summary>Where contact-form messages are delivered.</summary>
    public string ContactRecipient { get; set; } = "seattlequeercalendar@gmail.com";

    public string SmtpHost { get; set; } = "smtp.gmail.com";
    public int SmtpPort { get; set; } = 587;

    /// <summary>The Gmail account that sends the mail (also the From address).</summary>
    public string? Username { get; set; }

    /// <summary>A Gmail app password. Keep it in user secrets / environment variables, never in appsettings.json.</summary>
    public string? Password { get; set; }

    public string FromName { get; set; } = "Leons Queer Calendar";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password);
}

public interface IEmailSender
{
    bool IsConfigured { get; }
    Task SendContactMessageAsync(string name, string email, string? subject, string message, CancellationToken ct);
}

public class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    private readonly EmailOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;

    public async Task SendContactMessageAsync(string name, string email, string? subject, string message, CancellationToken ct)
    {
        var safeName = OneLine(name);
        var safeSubject = string.IsNullOrWhiteSpace(subject) ? "New message" : OneLine(subject);

        using var mail = new MailMessage
        {
            From = new MailAddress(_options.Username!, _options.FromName),
            Subject = $"[Contact] {safeSubject} — from {safeName}",
            Body = $"Name: {safeName}\nEmail: {email}\n\n{message}\n",
            IsBodyHtml = false,
        };
        mail.To.Add(_options.ContactRecipient);
        // Hitting "Reply" in Gmail goes straight to the visitor.
        mail.ReplyToList.Add(new MailAddress(email, safeName));

        using var client = new SmtpClient(_options.SmtpHost, _options.SmtpPort)
        {
            EnableSsl = true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = new NetworkCredential(_options.Username, _options.Password),
        };
        await client.SendMailAsync(mail, ct);
    }

    // Keep user text out of mail headers' line structure.
    private static string OneLine(string value) =>
        string.Join(' ', value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
