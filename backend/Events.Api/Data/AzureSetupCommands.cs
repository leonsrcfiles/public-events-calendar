using System.Net;
using System.Text.RegularExpressions;
using Azure.Storage.Blobs.Models;
using Events.Api.Models;
using Events.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Data;

// One-off admin commands for setting up Azure, run from your own computer while signed in with `az login`
// (see infrastructure/scripts/first-setup.ps1):
//
//   dotnet run --project backend/Events.Api --no-launch-profile -- grant-db-access --identity-name <name> --client-id <guid>
//       Lets the container app's managed identity use the Azure SQL database.
//   dotnet run --project backend/Events.Api --no-launch-profile -- import-sqlite --sqlite <events.db> [--images-folder <uploads folder>]
//       Replaces everything in the Azure SQL database with the contents of a local SQLite file and copies the
//       images to the public files. Run the app locally once with the latest code first, so the SQLite file has every column.
//   dotnet run --project backend/Events.Api --no-launch-profile -- copy-to-r2
//       Copies the public files (images and calendar data) from Azure Blob Storage to Cloudflare R2. Safe to run again: it
//       skips what's already there. Doesn't use the database. See infrastructure/scripts/move-to-r2.ps1.
public static partial class AzureSetupCommands
{
    public static readonly string[] Names = ["grant-db-access", "import-sqlite", CopyToR2];

    /// <summary>The command that doesn't need the database.</summary>
    public const string CopyToR2 = "copy-to-r2";

    public static async Task<int> RunAsync(string command, WebApplication app)
    {
        var config = app.Configuration;
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AzureSetup");
        if (command == CopyToR2)
        {
            try
            {
                return await CopyFilesAsync(app.Services.GetRequiredService<PublicStorage>(), logger);
            }
            catch (HttpRequestException ex)
            {
                logger.LogError("{Problem}{Hint}", ex.Message, ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                    ? " Check the key: Object Read & Write on this bucket, with the id and the secret each pasted whole."
                    : "");
                return 1;
            }
            catch (Azure.RequestFailedException ex)
            {
                logger.LogError("Azure Storage answered {Status} {Code}. Are you signed in (az login) as the admin?", ex.Status, ex.ErrorCode);
                return 1;
            }
        }

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
        if (db.Database.IsSqlite())
        {
            logger.LogError("{Command} works on Azure SQL: set Database__Provider=SqlServer and the connection string first.", command);
            return 1;
        }

        switch (command)
        {
            case "grant-db-access":
                return await GrantAccessAsync(db, config["identity-name"], config["client-id"], logger);
            case "import-sqlite":
                var images = scope.ServiceProvider.GetRequiredService<EventImages>();
                var snapshot = app.Services.GetRequiredService<PublicSnapshot>();
                var result = await ImportAsync(db, images, config["sqlite"], config["images-folder"], logger);
                if (result == 0) await snapshot.PublishAsync();
                return result;
            default:
                logger.LogError("Unknown command {Command}", command);
                return 1;
        }
    }

    private static async Task<int> CopyFilesAsync(PublicStorage storage, ILogger logger)
    {
        if (storage.AzureContainer is not { } from || storage.Files is not R2Files to)
        {
            logger.LogError("Set PublicStorage__ContainerUrl (Azure) and PublicStorage__R2__* first.");
            return 1;
        }

        int copied = 0, skipped = 0;
        long bytes = 0;
        await foreach (var file in from.GetBlobsAsync(BlobTraits.None, BlobStates.None, null, CancellationToken.None))
        {
            var name = file.Name.StartsWith(EventImages.PublicFolder, StringComparison.Ordinal) ? file.Name[EventImages.PublicFolder.Length..] : null;
            var isImage = EventImages.IsValidName(name);
            if (!isImage && !file.Name.StartsWith(PublicSnapshot.DataFolder, StringComparison.Ordinal))
            {
                logger.LogWarning("Left out {File}: not one of the site's files.", file.Name);
                continue;
            }

            // An image never changes. Calendar data does: only a newer copy replaces the one in R2, so running this again
            // after the move doesn't bring back an old calendar.
            var there = await to.LastWrittenAsync(file.Name);
            if (there is not null && (isImage || there >= file.Properties.LastModified))
            {
                skipped++;
                continue;
            }

            var content = (await from.GetBlobClient(file.Name).DownloadContentAsync()).Value.Content.ToArray();
            await to.WriteAsync(file.Name, content,
                isImage ? EventImages.ContentType(name!) : PublicSnapshot.ContentType,
                isImage ? EventImages.CacheControl : PublicSnapshot.CacheControl);
            copied++;
            bytes += content.Length;
            if (copied % 50 == 0) logger.LogInformation("{Copied} files copied so far…", copied);
        }
        logger.LogInformation("Copied {Copied} files ({Megabytes:0.0} MB) to R2; {Skipped} were already there.", copied, bytes / 1e6, skipped);
        return 0;
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,128}$")]
    private static partial Regex IdentityNamePattern();

    // Creates a database user for the managed identity, by its client id (so the server needn't look it up in
    // Entra ID), and makes it db_owner: the app creates its own tables on first start.
    private static async Task<int> GrantAccessAsync(EventsDbContext db, string? name, string? clientId, ILogger logger)
    {
        if (name is null || !IdentityNamePattern().IsMatch(name) || !Guid.TryParse(clientId, out var id))
        {
            logger.LogError("Pass --identity-name <managed identity name> --client-id <its client id>.");
            return 1;
        }

        var sid = "0x" + Convert.ToHexString(id.ToByteArray());
        // The name was checked against a strict pattern above and the SID is hex built from a Guid.
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync($"""
            IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'{name}')
                CREATE USER [{name}] WITH SID = {sid}, TYPE = E;
            IF IS_ROLEMEMBER('db_owner', N'{name}') = 0
                ALTER ROLE db_owner ADD MEMBER [{name}];
            """);
#pragma warning restore EF1002
        logger.LogInformation("{Name} can now use the database.", name);
        return 0;
    }

    private static async Task<int> ImportAsync(EventsDbContext target, EventImages images, string? sqlitePath, string? imagesFolder, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(sqlitePath))
        {
            logger.LogError("Pass --sqlite <path to events.db>.");
            return 1;
        }
        if (!File.Exists(sqlitePath))
        {
            logger.LogError("No file at {Path}. Pass a full path (relative paths start from {Folder}).",
                Path.GetFullPath(sqlitePath), Environment.CurrentDirectory);
            return 1;
        }
        if (!string.IsNullOrWhiteSpace(imagesFolder) && !Directory.Exists(imagesFolder))
        {
            logger.LogError("No folder at {Path}.", Path.GetFullPath(imagesFolder));
            return 1;
        }

        var sourceOptions = new DbContextOptionsBuilder<EventsDbContext>()
            .UseSqlite($"Data Source={Path.GetFullPath(sqlitePath)};Mode=ReadOnly")
            .Options;
        await using var source = new EventsDbContext(sourceOptions);

        var events = await source.Events.AsNoTracking().ToListAsync();
        var categories = await source.Categories.AsNoTracking().ToListAsync();
        var locations = await source.Locations.AsNoTracking().ToListAsync();
        var suggestions = await source.EventSuggestions.AsNoTracking().ToListAsync();
        var processed = await source.ProcessedPosts.AsNoTracking().ToListAsync();
        var runs = await source.BotRuns.AsNoTracking().ToListAsync();

        // One transaction, so a failed import leaves the database as it was.
        var strategy = target.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            target.ChangeTracker.Clear();
            await using var tx = await target.Database.BeginTransactionAsync();

            await target.Events.ExecuteDeleteAsync();
            await target.EventSuggestions.ExecuteDeleteAsync();
            await target.ProcessedPosts.ExecuteDeleteAsync();
            await target.Categories.ExecuteDeleteAsync();
            await target.Locations.ExecuteDeleteAsync();
            await target.BotRuns.ExecuteDeleteAsync();

            target.Events.AddRange(events);
            target.EventSuggestions.AddRange(suggestions);
            target.ProcessedPosts.AddRange(processed);
            await target.SaveChangesAsync();

            // Keep the numeric ids (the admin pages and bot runs refer to them).
            await InsertWithIdsAsync(target, "Categories", () => target.Categories.AddRange(categories));
            await InsertWithIdsAsync(target, "Locations", () => target.Locations.AddRange(locations));
            await InsertWithIdsAsync(target, "BotRuns", () => target.BotRuns.AddRange(runs));

            await tx.CommitAsync();
        });
        logger.LogInformation(
            "Imported {Events} events, {Categories} categories, {Locations} locations, {Suggestions} bot suggestions, {Runs} bot runs.",
            events.Count, categories.Count, locations.Count, suggestions.Count, runs.Count);

        if (!string.IsNullOrWhiteSpace(imagesFolder))
        {
            if (!images.ArePublicFiles)
            {
                logger.LogError("Set PublicStorage__ContainerUrl to copy images to the public files.");
                return 1;
            }
            int copied = 0, skipped = 0;
            foreach (var file in Directory.EnumerateFiles(imagesFolder))
            {
                var name = Path.GetFileName(file);
                if (!EventImages.IsValidName(name)) continue;
                await using var stream = File.OpenRead(file);
                if (await images.ImportAsync(name, stream, CancellationToken.None)) copied++; else skipped++;
            }
            logger.LogInformation("Copied {Copied} images to the public files ({Skipped} were already there).", copied, skipped);
        }
        return 0;
    }

    private static async Task InsertWithIdsAsync(EventsDbContext db, string table, Action add)
    {
        // Table names are the constants passed above, never user input.
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync($"SET IDENTITY_INSERT [{table}] ON");
        add();
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync($"SET IDENTITY_INSERT [{table}] OFF");
#pragma warning restore EF1002
    }
}
