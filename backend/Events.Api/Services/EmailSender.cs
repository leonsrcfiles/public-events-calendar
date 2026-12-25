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
        // Which step failed goes into the error, with the mail server's own reply (see EmailSendException).
        var step = "connecting";
        try
        {
            await client.ConnectAsync(_options.SmtpHost, _options.SmtpPort, security, ct);
            step = "signing in";
            // Gmail shows app passwords in groups ("abcd efgh ijkl mnop"); the spaces aren't part of the password.
            await client.AuthenticateAsync(_options.Username!.Trim(), _options.Password!.Replace(" ", ""), ct);
            step = "sending";
            await client.SendAsync(mail, ct);
            step = "disconnecting";
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new EmailSendException($"{_options.SmtpHost}:{_options.SmtpPort}", step, _options.Username!.Trim(), ex);
        }
    }

    // Keep user text out of mail headers' line structure.
    private static string OneLine(string value) =>
        string.Join(' ', value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}

// A failed send, with everything needed to fix it in one line of the log: the server, the step that failed
// (connecting / signing in / sending), the account, the server's reply (SMTP status code and text) and, for the usual
// Gmail replies, what to do. The visitor only ever sees a generic message.
public class EmailSendException(string server, string step, string account, Exception inner)
    : Exception($"Email to {server} failed while {step} (as {account}): {Describe(inner)}{Hint(inner)}", inner)
{
    public string Step { get; } = step;

    private static string Describe(Exception ex) => ex switch
    {
        MailKit.Net.Smtp.SmtpCommandException smtp =>
            $"SMTP {(int)smtp.StatusCode} {smtp.StatusCode} ({smtp.ErrorCode}): {smtp.Message}",
        _ => $"{ex.GetType().Name}: {ex.Message}" + (ex.InnerException is { } cause ? $" <- {cause.GetType().Name}: {cause.Message}" : ""),
    };

    // Gmail's common refusals, in plain words.
    private static string Hint(Exception ex)
    {
        var text = ex.ToString();
        if (text.Contains("5.7.8")) return " | Gmail didn't accept the username or app password: make a new app password and update EMAIL_PASSWORD.";
        if (text.Contains("5.7.9")) return " | Gmail wants an app password, not the account's normal password.";
        if (text.Contains("5.7.0") || text.Contains("5.7.14")) return " | Gmail blocked the sign-in: check the account's security alerts.";
        if (ex is System.Net.Sockets.SocketException || ex.InnerException is System.Net.Sockets.SocketException) return " | Couldn't reach the mail server (network or port blocked).";
        return "";
    }
}
