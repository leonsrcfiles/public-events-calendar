using Events.Api.Data;
using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Services;

public static class ImageCleanup
{
    /// <summary>Deletes an image once no event and no pending bot suggestion shows it. Call after saving changes.</summary>
    public static async Task DeleteIfUnusedAsync(EventsDbContext db, EventImages images, string image, ILogger logger, CancellationToken ct)
    {
        if (image.Length == 0
            || await db.Events.AnyAsync(e => e.Image == image, ct)
            || await db.EventSuggestions.AnyAsync(s => s.Image == image && s.Status == SuggestionStatus.Pending, ct)) return;
        try
        {
            await images.DeleteAsync(image, ct);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or Azure.RequestFailedException)
        {
            logger.LogWarning(ex, "Couldn't delete image {Image}", image);
        }
    }
}
