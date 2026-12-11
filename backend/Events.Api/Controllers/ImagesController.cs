using Events.Api.Auth;
using Events.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/images")]
public class ImagesController(EventImages images, ILogger<ImagesController> logger) : ControllerBase
{
    public record UploadResponse(string Image);

    // Admin only: upload an image or GIF for an event. The event form then saves the returned name.
    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    [RequestSizeLimit(EventImages.MaxBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = EventImages.MaxBytes + 64 * 1024)]
    public async Task<ActionResult<UploadResponse>> Upload(IFormFile? file, CancellationToken ct)
    {
        if (file is null)
        {
            ModelState.AddModelError("file", "Choose an image to upload.");
            return ValidationProblem(ModelState);
        }
        if (file.Length > EventImages.MaxBytes)
        {
            ModelState.AddModelError("file", "Images can be up to 10 MB.");
            return ValidationProblem(ModelState);
        }

        var name = await images.SaveAsync(file, ct);
        if (name is null)
        {
            ModelState.AddModelError("file", "That file isn't a JPEG, PNG, GIF or WebP image.");
            return ValidationProblem(ModelState);
        }

        logger.LogInformation("Image {Image} uploaded by {User}", name,
            User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown");
        return Ok(new UploadResponse(name));
    }

    // Public: names are random and never reused, so browsers may cache them for good.
    // In Azure, images live in the public blob container and the site links to them there; this just redirects.
    [HttpGet("{name}")]
    [AllowAnonymous]
    public IActionResult Get(string name)
    {
        if (images.PublicUrl(name) is { } url) return Redirect(url.ToString());

        var path = images.FullPath(name);
        if (path is null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return PhysicalFile(path, EventImages.ContentType(name));
    }
}
