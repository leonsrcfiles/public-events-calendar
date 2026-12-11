using System.Text.RegularExpressions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Events.Api.Services;

public class ImageOptions
{
    public const string Section = "Images";

    /// <summary>Folder for uploaded event images when no blob container is set. Relative paths are under the app's content root.</summary>
    public string Path { get; set; } = "uploads";
}

// Stores event images (JPEG, PNG, GIF, WebP) under random names: in the public blob container in Azure
// (images/<name>, served to browsers straight from Blob Storage), or in a folder on disk locally.
public partial class EventImages
{
    public const long MaxBytes = 10 * 1024 * 1024;

    /// <summary>Folder for images inside the public blob container.</summary>
    public const string BlobFolder = "images/";

    private static readonly Dictionary<string, string> ContentTypes = new()
    {
        ["jpg"] = "image/jpeg",
        ["png"] = "image/png",
        ["gif"] = "image/gif",
        ["webp"] = "image/webp",
    };

    private readonly string folder;
    private readonly BlobContainerClient? container;

    public EventImages(IConfiguration configuration, IWebHostEnvironment env, PublicStorage storage)
    {
        container = storage.Container;
        var options = configuration.GetSection(ImageOptions.Section).Get<ImageOptions>() ?? new ImageOptions();
        folder = System.IO.Path.GetFullPath(System.IO.Path.Combine(env.ContentRootPath, options.Path));
        if (container is null) Directory.CreateDirectory(folder);
    }

    [GeneratedRegex("^[0-9a-f]{32}\\.(jpg|png|gif|webp)$")]
    private static partial Regex NamePattern();

    /// <summary>True for names this class could have made (no paths, no other extensions).</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>True when images live in Blob Storage (browsers load them from PublicUrl).</summary>
    public bool InBlobStorage => container is not null;

    public async Task<bool> ExistsAsync(string name, CancellationToken ct = default)
    {
        if (!IsValidName(name)) return false;
        if (container is null) return File.Exists(PathFor(name));
        return (await container.GetBlobClient(BlobFolder + name).ExistsAsync(ct)).Value;
    }

    /// <summary>The image's file on disk (local storage only), or null.</summary>
    public string? FullPath(string name) =>
        container is null && IsValidName(name) && File.Exists(PathFor(name)) ? PathFor(name) : null;

    /// <summary>The image's public Blob Storage address (blob storage only), or null.</summary>
    public Uri? PublicUrl(string name) =>
        container is not null && IsValidName(name) ? container.GetBlobClient(BlobFolder + name).Uri : null;

    public static string ContentType(string name) => ContentTypes[System.IO.Path.GetExtension(name).TrimStart('.')];

    /// <summary>Saves the upload and returns its new name, or null if the file isn't a supported image.</summary>
    public async Task<string?> SaveAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length == 0 || file.Length > MaxBytes) return null;

        // Decide the type from the file's first bytes, not from its name or the browser's claim.
        var header = new byte[12];
        await using (var peek = file.OpenReadStream())
        {
            var read = await peek.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            if (read < header.Length) return null;
        }
        var extension = Sniff(header);
        if (extension is null) return null;

        var name = $"{Guid.NewGuid():N}.{extension}";
        await using var input = file.OpenReadStream();
        await WriteAsync(name, input, ct);
        return name;
    }

    /// <summary>Saves image bytes (e.g. a flyer the event bot downloaded) and returns the new name, or null if they aren't a supported image.</summary>
    public async Task<string?> SaveAsync(byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length < 12 || bytes.Length > MaxBytes) return null;
        var extension = Sniff(bytes);
        if (extension is null) return null;

        var name = $"{Guid.NewGuid():N}.{extension}";
        using var input = new MemoryStream(bytes, writable: false);
        await WriteAsync(name, input, ct);
        return name;
    }

    /// <summary>Copies an existing image under its own name (moving images from disk to Blob Storage). Returns false if it was already there.</summary>
    public async Task<bool> ImportAsync(string name, Stream content, CancellationToken ct)
    {
        if (!IsValidName(name)) throw new ArgumentException($"Not an image name: {name}", nameof(name));
        if (await ExistsAsync(name, ct)) return false;
        await WriteAsync(name, content, ct);
        return true;
    }

    /// <summary>The image's content type from its first bytes (image/jpeg, image/png, image/gif, image/webp), or null.</summary>
    public static string? MediaTypeOf(byte[] bytes) =>
        bytes.Length >= 12 && Sniff(bytes) is { } extension ? ContentTypes[extension] : null;

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        if (!IsValidName(name)) return;
        if (container is null)
        {
            File.Delete(PathFor(name));
            return;
        }
        await container.GetBlobClient(BlobFolder + name).DeleteIfExistsAsync(cancellationToken: ct);
    }

    private async Task WriteAsync(string name, Stream content, CancellationToken ct)
    {
        if (container is null)
        {
            await using var output = new FileStream(PathFor(name), FileMode.CreateNew, FileAccess.Write);
            await content.CopyToAsync(output, ct);
            return;
        }

        // Names are random and never reused, so browsers may cache them for good.
        await container.GetBlobClient(BlobFolder + name).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = ContentType(name),
                CacheControl = "public, max-age=31536000, immutable",
            },
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
        }, ct);
    }

    private string PathFor(string name) => System.IO.Path.Combine(folder, name);

    private static string? Sniff(byte[] b)
    {
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "png";
        if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8' && (b[4] == '7' || b[4] == '9') && b[5] == 'a') return "gif";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "webp";
        return null;
    }
}
