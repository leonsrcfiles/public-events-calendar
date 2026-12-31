using System.Collections.Concurrent;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs.Models;
using Events.Api.Contracts;
using Events.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Events.Api.Services;

// Writes what the public calendar shows (the same JSON as GET /api/events, /api/categories, /api/locations and
// /api/taglines) to the public blob container as data/events.json, data/categories.json, data/locations.json and
// data/taglines.json.
// Visitors' browsers read these files instead of calling the API, so the API and the database (which pause when
// idle to stay inside Azure's free allowances) only wake up for admins, the contact form and the daily bot.
// Written after every successful admin change, when the API starts, and after the daily bot check.
public class PublicSnapshot(
    IServiceScopeFactory scopes,
    PublicStorage storage,
    IOptions<JsonOptions> json,
    ILogger<PublicSnapshot> logger)
{
    public const string DataFolder = "data/";

    // How long ReadAsync keeps a file in memory. (The bot job writes the files from another process.)
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, (byte[] Content, DateTime ReadUtc)> copies = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private int requested;

    public bool Enabled => storage.Container is not null;

    /// <summary>The snapshot file with the same JSON as a public list endpoint, or null for any other path.</summary>
    public static string? FileFor(PathString path) => path.Value?.TrimEnd('/').ToLowerInvariant() switch
    {
        "/api/events" => "events.json",
        "/api/categories" => "categories.json",
        "/api/locations" => "locations.json",
        "/api/taglines" => "taglines.json",
        _ => null,
    };

    /// <summary>A published file's content, or null when it hasn't been published yet.</summary>
    public async Task<byte[]?> ReadAsync(string file, CancellationToken ct = default)
    {
        if (storage.Container is null) return null;
        if (copies.TryGetValue(file, out var copy) && DateTime.UtcNow - copy.ReadUtc < KeepFor) return copy.Content;
        try
        {
            var download = await storage.Container.GetBlobClient(DataFolder + file).DownloadContentAsync(ct);
            var content = download.Value.Content.ToArray();
            copies[file] = (content, DateTime.UtcNow);
            return content;
        }
        catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status404NotFound)
        {
            return null;
        }
    }

    /// <summary>Writes the snapshot. Requests that arrive while one is being written are folded into one more write.</summary>
    public async Task PublishAsync(CancellationToken ct = default)
    {
        if (storage.Container is null) return;

        Interlocked.Increment(ref requested);
        await gate.WaitAsync(ct);
        try
        {
            // Another caller already wrote a snapshot that includes this request's changes.
            if (Interlocked.Exchange(ref requested, 0) == 0) return;
            await WriteAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>PublishAsync that logs failures instead of throwing (for background use).</summary>
    public async Task TryPublishAsync()
    {
        try
        {
            await PublishAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't write the public calendar snapshot");
        }
    }

    private async Task WriteAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();

        var events = await db.Events.AsNoTracking().OrderBy(e => e.Start).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var locations = await db.Locations.AsNoTracking().ToListAsync(ct);
        var taglines = await db.Taglines.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);

        var options = json.Value.JsonSerializerOptions;
        await UploadAsync("events.json", JsonSerializer.SerializeToUtf8Bytes(events.Select(EventResponse.From).ToList(), options), ct);
        await UploadAsync("categories.json", JsonSerializer.SerializeToUtf8Bytes(categories.Select(CategoryResponse.From).ToList(), options), ct);
        await UploadAsync("locations.json", JsonSerializer.SerializeToUtf8Bytes(
            locations.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).Select(LocationResponse.From).ToList(), options), ct);
        await UploadAsync("taglines.json", JsonSerializer.SerializeToUtf8Bytes(taglines.Select(TaglineResponse.From).ToList(), options), ct);

        logger.LogInformation("Public calendar snapshot written: {Events} events, {Categories} categories, {Locations} locations",
            events.Count, categories.Count, locations.Count);
    }

    private async Task UploadAsync(string file, byte[] content, CancellationToken ct)
    {
        using var stream = new MemoryStream(content, writable: false);
        await storage.Container!.GetBlobClient(DataFolder + file).UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = "application/json; charset=utf-8",
                // Browsers check for a newer copy on every visit (a cheap 304 when nothing changed).
                CacheControl = "no-cache",
            },
        }, ct);
        copies[file] = (content, DateTime.UtcNow);
    }
}
