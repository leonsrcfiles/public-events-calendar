using Events.Api.Contracts;
using Events.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/contact")]
[AllowAnonymous]
public class ContactController(IEmailSender email, IWebHostEnvironment env, ILogger<ContactController> logger) : ControllerBase
{
    public const string RateLimitPolicy = "contact";

    // Public: anyone can send a message to the calendar's inbox.
    [HttpPost]
    [EnableRateLimiting(RateLimitPolicy)]
    public async Task<IActionResult> Send(ContactRequest request, CancellationToken ct)
    {
        // Bots that fill in the hidden field get a fake success and nothing is sent.
        if (!string.IsNullOrEmpty(request.Website))
        {
            logger.LogInformation("Contact form honeypot triggered; message dropped");
            return Accepted();
        }

        if (!email.IsConfigured)
        {
            if (env.IsDevelopment())
            {
                logger.LogWarning(
                    "Email isn't configured, so this contact message was only logged.\nFrom: {Name} <{Email}>\nSubject: {Subject}\n{Message}",
                    request.Name, request.Email, request.Subject, request.Message);
                return Accepted();
            }

            logger.LogError("Contact form used but Email:Username / Email:Password aren't configured");
            return Problem("The contact form isn't available right now.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            await email.SendContactMessageAsync(request.Name!.Trim(), request.Email!.Trim(), request.Subject?.Trim(), request.Message!.Trim(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The reason (step, server reply, hint) is in the message itself, so it shows even where only the
            // message is read; the full exception is logged with it.
            logger.LogError(ex, "Failed to send contact message: {Reason}", ex.Message);
            return Problem("We couldn't send your message. Please try again later.", statusCode: StatusCodes.Status502BadGateway);
        }

        logger.LogInformation("Contact message sent");
        return Accepted();
    }
}
