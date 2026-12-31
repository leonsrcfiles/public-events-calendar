namespace Events.Api.Data;

// Gets the database ready (tables, columns added since, sample data in Development) the first time something needs
// it, instead of when the API starts.
//
// Why: in Azure the API sleeps when idle, and the free database pauses after 15 minutes idle and has a monthly
// allowance of free time. A contact-form message wakes the API but doesn't need the database, so it must not wake
// (or wait for) it: that kept the contact form slow, used up the free time, and would have stopped the contact form
// altogether if the database were paused for the rest of the month.
public sealed class DatabaseStartup(IServiceProvider services, IWebHostEnvironment env, ILogger<DatabaseStartup> logger)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool ready;

    public bool IsReady => ready;

    /// <summary>Requests that never touch the database, so they don't wake it.</summary>
    public static bool NeedsNoDatabase(HttpRequest request) =>
        request.Path.StartsWithSegments("/api/contact", StringComparison.OrdinalIgnoreCase)
        || request.Path.StartsWithSegments("/api/health", StringComparison.OrdinalIgnoreCase)
        // Showing an image only reads the file (or redirects to it).
        || (HttpMethods.IsGet(request.Method)
            && request.Path.StartsWithSegments("/api/images", StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets the database up once. If it fails (e.g. the database can't be reached), the next call tries again.</summary>
    public async Task EnsureReadyAsync(CancellationToken ct = default)
    {
        if (ready) return;
        await gate.WaitAsync(ct);
        try
        {
            if (ready) return;
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
            var created = await db.Database.EnsureCreatedAsync(ct);
            // Before anything reads whole Locations rows.
            NeighborhoodSetup.Initialize(db);
            // Before anything reads whole Events or EventSuggestions rows.
            var sourcesAreNew = SourceSetup.EnsureSchema(db) || created;
            InstagramColumnSetup.Initialize(db);
            // Columns first: the other setup steps read whole Events rows, which fails while a mapped column is missing.
            RecurrenceSetup.Initialize(db);
            CategorySetup.Initialize(db, created);
            LocationSetup.Initialize(db, created);
            TaglineSetup.Initialize(db, created);
            BotSetup.Initialize(db);
            // Again for EventSuggestions, in case BotSetup only just created that table on an older file.
            RecurrenceSetup.Initialize(db);
            SourceSetup.EnsureSchema(db);
            if (sourcesAreNew) SourceSetup.Seed(db);
            // Sample events only for a brand-new local database, so clearing the calendar doesn't bring them back.
            if (env.IsDevelopment() && created)
            {
                SeedData.Initialize(db);
            }
            ready = true;
            logger.LogInformation("Database ready");
        }
        finally
        {
            gate.Release();
        }
    }
}
