using MailKit.Security;
using MimeKit;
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

// Sends with MailKit: System.Net.Mail.SmtpClient (used before) is no longer recommended by Microsoft and on Linux
// it failed against Gmail with only "The connection was closed" during AUTH, hiding Gmail's real reply.
public class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    private readonly EmailOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;

    public async Task SendContactMessageAsync(string name, string email, string? subject, string message, CancellationToken ct)
    {
        var safeName = OneLine(name);
        var safeSubject = string.IsNullOrWhiteSpace(subject) ? "New message" : OneLine(subject);

        var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(_options.FromName, _options.Username!.Trim()));
        mail.To.Add(MailboxAddress.Parse(_options.ContactRecipient));
        // Hitting "Reply" in Gmail goes straight to the visitor.
        mail.ReplyTo.Add(new MailboxAddress(safeName, email));
        mail.Subject = $"[Contact] {safeSubject} — from {safeName}";
        mail.Body = new TextPart("plain") { Text = $"Name: {safeName}\nEmail: {email}\n\n{message}\n" };

        using var client = new MailKit.Net.Smtp.SmtpClient { Timeout = 30_000 };
        // Port 465 = TLS from the start; 587 (default) = STARTTLS.
        var security = _options.SmtpPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(_options.SmtpHost, _options.SmtpPort, security, ct);
        // Gmail shows app passwords in groups ("abcd efgh ijkl mnop"); the spaces aren't part of the password.
        await client.AuthenticateAsync(_options.Username!.Trim(), _options.Password!.Replace(" ", ""), ct);
        await client.SendAsync(mail, ct);
        await client.DisconnectAsync(true, ct);
    }

    // Keep user text out of mail headers' line structure.
    private static string OneLine(string value) =>
        string.Join(' ', value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
