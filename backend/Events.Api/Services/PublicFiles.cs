using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Events.Api.Services;

/// <summary>
/// Where the public files live (images/*, data/*.json): Cloudflare R2 or Azure Blob Storage. Paths are made by this app
/// (letters, digits, dots, dashes and slashes). Failures throw <see cref="HttpRequestException"/> or
/// <see cref="RequestFailedException"/>.
/// </summary>
public interface IPublicFiles
{
    /// <summary>The address browsers load the file from.</summary>
    Uri PublicUrl(string path);

    /// <summary>When the file was last written, or null when it isn't there.</summary>
    Task<DateTimeOffset?> LastWrittenAsync(string path, CancellationToken ct = default);

    /// <summary>The file's content, or null when it isn't there.</summary>
    Task<byte[]?> ReadAsync(string path, CancellationToken ct = default);

    Task WriteAsync(string path, byte[] content, string contentType, string cacheControl, CancellationToken ct = default);

    /// <summary>Deletes the file if it's there.</summary>
    Task DeleteAsync(string path, CancellationToken ct = default);
}

/// <summary>Files in an Azure Blob Storage container.</summary>
public sealed class AzureFiles(BlobContainerClient container) : IPublicFiles
{
    public Uri PublicUrl(string path) => container.GetBlobClient(path).Uri;

    public async Task<DateTimeOffset?> LastWrittenAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return (await container.GetBlobClient(path).GetPropertiesAsync(cancellationToken: ct)).Value.LastModified;
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<byte[]?> ReadAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return (await container.GetBlobClient(path).DownloadContentAsync(ct)).Value.Content.ToArray();
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task WriteAsync(string path, byte[] content, string contentType, string cacheControl, CancellationToken ct = default)
    {
        using var stream = new MemoryStream(content, writable: false);
        await container.GetBlobClient(path).UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType, CacheControl = cacheControl },
        }, ct);
    }

    public async Task DeleteAsync(string path, CancellationToken ct = default) =>
        await container.GetBlobClient(path).DeleteIfExistsAsync(cancellationToken: ct);
}

public class R2Options
{
    /// <summary>Cloudflare account id (R2 > Overview). Not a secret.</summary>
    public string AccountId { get; set; } = string.Empty;

    public string Bucket { get; set; } = string.Empty;

    /// <summary>The bucket's own domain, e.g. https://files.leonsqueercalendar.com. Setting it turns R2 on.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>An R2 API token's key id and secret ("Object Read &amp; Write" on this bucket only).</summary>
    public string AccessKeyId { get; set; } = string.Empty;

    public string SecretAccessKey { get; set; } = string.Empty;

    /// <summary>Only for tests: another address for the storage API.</summary>
    public string Endpoint { get; set; } = string.Empty;
}

/// <summary>
/// Files in a Cloudflare R2 bucket, through its S3-compatible API: plain HTTP requests, each signed with the secret key
/// (AWS Signature Version 4, https://docs.aws.amazon.com/AmazonS3/latest/API/sig-v4-header-based-auth.html).
/// </summary>
public sealed class R2Files : IPublicFiles, IDisposable
{
    private const int Attempts = 4;

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(100) };
    private readonly R2Options options;
    private readonly Uri endpoint;
    private readonly string publicUrl;

    public R2Files(R2Options options)
    {
        foreach (var (name, value) in new[]
                 {
                     ("AccountId", options.AccountId), ("Bucket", options.Bucket),
                     ("AccessKeyId", options.AccessKeyId), ("SecretAccessKey", options.SecretAccessKey),
                 })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"PublicStorage:R2:{name} isn't set, but PublicStorage:R2:PublicUrl is. See docs/DEPLOY.md.");
            }
        }
        this.options = options;
        endpoint = new Uri(options.Endpoint.Length > 0 ? options.Endpoint : $"https://{options.AccountId.Trim()}.r2.cloudflarestorage.com");
        publicUrl = options.PublicUrl.Trim().TrimEnd('/');
    }

    public Uri PublicUrl(string path) => new($"{publicUrl}/{path}");

    public async Task<DateTimeOffset?> LastWrittenAsync(string path, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Head, path, null, null, null, ct);
        return response.StatusCode == HttpStatusCode.NotFound ? null : response.Content.Headers.LastModified ?? DateTimeOffset.MinValue;
    }

    public async Task<byte[]?> ReadAsync(string path, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, null, null, ct);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task WriteAsync(string path, byte[] content, string contentType, string cacheControl, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Put, path, content, contentType, cacheControl, ct);
        // "Not found" here means the bucket.
        if (response.StatusCode == HttpStatusCode.NotFound) throw new HttpRequestException($"R2 has no bucket named {options.Bucket}.");
    }

    // Deleting a file that isn't there is fine for R2 too.
    public async Task DeleteAsync(string path, CancellationToken ct = default) =>
        (await SendAsync(HttpMethod.Delete, path, null, null, null, ct)).Dispose();

    public void Dispose() => http.Dispose();

    // Sends the request, again after a short wait when R2 is busy or unreachable. Every request here can safely be repeated.
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, byte[]? content, string? contentType, string? cacheControl, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            string problem;
            Exception? cause = null;
            try
            {
                using var request = Sign(method, path, content, contentType, cacheControl, DateTimeOffset.UtcNow);
                var response = await http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound) return response;

                using (response)
                {
                    // The body says why, e.g. <Code>SignatureDoesNotMatch</Code>.
                    var body = await response.Content.ReadAsStringAsync(ct);
                    problem = $"it answered {(int)response.StatusCode} {(body.Length > 300 ? body[..300] : body)}".TrimEnd();
                    if ((int)response.StatusCode is < 500 and not 429)
                    {
                        throw new HttpRequestException($"R2 refused {method} {path}: {problem}", null, response.StatusCode);
                    }
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null)
            {
                (problem, cause) = (ex.Message, ex);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                (problem, cause) = ("it took too long", ex);
            }
            if (attempt == Attempts) throw new HttpRequestException($"R2 couldn't {method} {path}: {problem}", cause);
            await Task.Delay(TimeSpan.FromMilliseconds(300 * Math.Pow(3, attempt - 1)), ct);
        }
    }

    internal HttpRequestMessage Sign(
        HttpMethod method, string path, byte[]? content, string? contentType, string? cacheControl, DateTimeOffset now)
    {
        var uri = new Uri(endpoint, $"/{options.Bucket}/{path}");
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/s3/aws4_request";
        var contentHash = Hex(SHA256.HashData(content ?? []));

        // The signed headers, in alphabetical order.
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}",
            ["x-amz-content-sha256"] = contentHash,
            ["x-amz-date"] = stamp,
        };
        if (cacheControl is not null) headers["cache-control"] = cacheControl;
        if (contentType is not null) headers["content-type"] = contentType;
        var names = string.Join(';', headers.Keys);

        var canonical = $"{method.Method}\n{uri.AbsolutePath}\n\n{string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n"))}\n{names}\n{contentHash}";
        var toSign = $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + options.SecretAccessKey.Trim());
        foreach (var part in scope.Split('/')) key = Hmac(key, part);

        var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", contentHash);
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={options.AccessKeyId.Trim()}/{scope}, SignedHeaders={names}, Signature={Hex(Hmac(key, toSign))}");
        // Without validation, so the header is sent exactly as it was signed.
        if (cacheControl is not null) request.Headers.TryAddWithoutValidation("Cache-Control", cacheControl);
        if (content is not null)
        {
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }
        return request;
    }

    private static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
