using Azure.Identity;
using Azure.Storage.Blobs;

namespace Events.Api.Services;

public class PublicStorageOptions
{
    public const string Section = "PublicStorage";

    /// <summary>
    /// Address of the public Azure blob container, e.g. https://stlqcprod.blob.core.windows.net/public. Used when R2
    /// isn't set. Both empty locally: images then stay on disk and no public snapshot is written.
    /// </summary>
    public string ContainerUrl { get; set; } = string.Empty;

    /// <summary>Cloudflare R2: used instead of the Azure container once its PublicUrl is set.</summary>
    public R2Options R2 { get; set; } = new();
}

// The public files on the live site: visitors' browsers read the calendar snapshot (data/*.json) and event images
// (images/*) straight from there, so public visits never wake the API or the database.
// Azure is signed in to with Entra ID: the container app's managed identity in Azure (AZURE_CLIENT_ID), or your az login
// locally. R2 with an API token's keys.
public class PublicStorage
{
    public PublicStorage(IConfiguration configuration)
    {
        var options = configuration.GetSection(PublicStorageOptions.Section).Get<PublicStorageOptions>() ?? new PublicStorageOptions();
        if (!string.IsNullOrWhiteSpace(options.ContainerUrl))
        {
            AzureContainer = new BlobContainerClient(new Uri(options.ContainerUrl), new DefaultAzureCredential());
        }
        Files = !string.IsNullOrWhiteSpace(options.R2.PublicUrl) ? new R2Files(options.R2)
            : AzureContainer is not null ? new AzureFiles(AzureContainer)
            : null;
    }

    /// <summary>The public files, or null when there are none (locally).</summary>
    public IPublicFiles? Files { get; }

    /// <summary>The Azure container, also when R2 is in use (for copying its files over).</summary>
    public BlobContainerClient? AzureContainer { get; }
}
