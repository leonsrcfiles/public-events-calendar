using Azure.Identity;
using Azure.Storage.Blobs;

namespace Events.Api.Services;

public class PublicStorageOptions
{
    public const string Section = "PublicStorage";

    /// <summary>
    /// Address of the public blob container, e.g. https://stlqcprod.blob.core.windows.net/public. Empty locally:
    /// images then stay on disk and no public snapshot is written.
    /// </summary>
    public string ContainerUrl { get; set; } = string.Empty;
}

// The public Blob Storage container (Azure only). Visitors' browsers read the calendar snapshot (data/*.json) and
// event images (images/*) straight from it, so public visits never wake the API or the database.
// Signs in with Entra ID: the container app's managed identity in Azure (AZURE_CLIENT_ID), or your az login locally.
public class PublicStorage
{
    public PublicStorage(IConfiguration configuration)
    {
        var options = configuration.GetSection(PublicStorageOptions.Section).Get<PublicStorageOptions>() ?? new PublicStorageOptions();
        if (!string.IsNullOrWhiteSpace(options.ContainerUrl))
        {
            Container = new BlobContainerClient(new Uri(options.ContainerUrl), new DefaultAzureCredential());
        }
    }

    public BlobContainerClient? Container { get; }
}
