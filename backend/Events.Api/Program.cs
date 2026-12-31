using Events.Api.Auth;
using Events.Api.Data;
using Events.Api.Services;
using Events.Api.Services.Bot;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging ----------
// In Azure, every console line becomes its own row in Log Analytics, so a multi-line entry (the message, then the
// exception under it) was split into rows and the first one ("Failed to send contact message") said nothing.
// Outside Development each entry is now ONE line of JSON: level, category, message, the full exception (inner
// exceptions included) and its scopes, which carry the request's TraceId (the middle part of the "traceId" in error
// responses) and path. Locally the readable multi-line console stays. Queries: docs/LOGS.md.
if (!builder.Environment.IsDevelopment())
{
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.UseUtcTimestamp = true;
        options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    });
}

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

// ---------- Database: SQLite locally, Azure SQL in Azure (Database:Provider = SqlServer) ----------
var useSqlServer = string.Equals(builder.Configuration["Database:Provider"], "SqlServer", StringComparison.OrdinalIgnoreCase);
builder.Services.AddDbContext<EventsDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("Events");
    if (useSqlServer)
    {
        // The free Azure SQL database pauses when idle; the first connection waits while it resumes.
        options.UseSqlServer(connectionString, sql => sql
            .EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(30), errorNumbersToAdd: null)
            .CommandTimeout(60));
    }
    else
    {
        options.UseSqlite(connectionString);
    }
});

// ---------- Email (contact form) ----------
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.Section));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

// ---------- Public files: event images and the calendar snapshot (R2 or Blob Storage on the live site, images on disk locally) ----------
builder.Services.AddSingleton<PublicStorage>();
builder.Services.AddSingleton<EventImages>();
builder.Services.AddSingleton<PublicSnapshot>();
builder.Services.AddSingleton<DatabaseStartup>();
builder.Services.AddSingleton<OldEvents>();

// ---------- Event bot: reads locations' events pages with its own readers (no AI), saves events for review ----------
builder.Services.Configure<EventBotOptions>(builder.Configuration.GetSection(EventBotOptions.Section));
builder.Services.AddHttpClient<WebPageReader>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; LeonsQueerCalendarBot/1.0)");
});
builder.Services.AddHttpClient(EventBot.ImageClient, c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient<InstagramClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<EventBot>();
builder.Services.AddHostedService<EventBotScheduler>();

// ---------- Authentication: Microsoft Entra ID access tokens ----------
var azureAd = builder.Configuration.GetSection("AzureAd");
var instance = (azureAd["Instance"] ?? "https://login.microsoftonline.com/").TrimEnd('/');
var tenantId = azureAd["TenantId"] ?? string.Empty;
var clientId = azureAd["ClientId"] ?? string.Empty;
var authConfigured = !string.IsNullOrWhiteSpace(tenantId) && !string.IsNullOrWhiteSpace(clientId);

if (!authConfigured && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("AzureAd:TenantId and AzureAd:ClientId must be configured outside Development.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = $"{instance}/{tenantId}/v2.0";
        options.MapInboundClaims = false; // keep Entra claim names ("roles", "scp", "oid")
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuers = [$"{instance}/{tenantId}/v2.0", $"https://sts.windows.net/{tenantId}/"],
            ValidateAudience = true,
            ValidAudiences = [clientId, $"api://{clientId}"],
            ValidateLifetime = true,
            RoleClaimType = "roles",
            NameClaimType = "name",
        };
    });

builder.Services.AddAuthorizationBuilder()
    // Admins must have the Events.Admin app role AND a token issued for the Events.Manage scope.
    .AddPolicy(AuthPolicies.Admin, policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(AuthPolicies.AdminRole)
        .RequireAssertion(ctx => ctx.User.FindFirst("scp")?.Value
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Contains(AuthPolicies.ManageScope) == true))
    // Secure by default: any endpoint without [AllowAnonymous] requires an admin.
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireRole(AuthPolicies.AdminRole)
        .Build());

// ---------- CORS: only the configured frontend origins ----------
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(allowedOrigins)
    .WithHeaders("Authorization", "Content-Type")
    .WithMethods("GET", "POST", "PUT", "DELETE")));

// ---------- Rate limiting: per visitor, and a total for the contact form (Services/RequestLimits.cs) ----------
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = RequestLimits.Create();
});

var app = builder.Build();

var snapshot = app.Services.GetRequiredService<PublicSnapshot>();
var oldEvents = app.Services.GetRequiredService<OldEvents>();
// The database is set up on first use, not here: see Data/DatabaseStartup.cs.
var database = app.Services.GetRequiredService<DatabaseStartup>();

// One-off Azure setup commands (see Data/AzureSetupCommands.cs), run from an admin's computer.
if (args.Length > 0 && AzureSetupCommands.Names.Contains(args[0]))
{
    if (args[0] != AzureSetupCommands.CopyToR2) await database.EnsureReadyAsync();
    return await AzureSetupCommands.RunAsync(args[0], app);
}

// The scheduled bot job in Azure: check every location once, refresh the public snapshot, exit.
if (args.Contains("--run-bot"))
{
    await database.EnsureReadyAsync(app.Lifetime.ApplicationStopping);
    var finished = await app.Services.GetRequiredService<EventBot>().RunNowAsync("daily", app.Lifetime.ApplicationStopping);
    await snapshot.PublishAsync();
    return finished ? 0 : 1;
}


if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}
else
{
    app.UseExceptionHandler(); // no stack traces to the public
    app.UseHsts();
}

app.UseHttpsRedirection();

// Basic security headers for an API that only returns JSON.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    await next();
});

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// In Azure, only admins may wake the database: everyone else gets the published snapshot. The free database allowance
// is about 55 hours awake a month, so anyone calling /api/events every few minutes could otherwise use it up and
// lock the admins out until the 1st. Must stay before the database step below.
app.Use(async (context, next) =>
{
    if (!snapshot.Enabled
        || context.User.IsInRole(AuthPolicies.AdminRole)
        || DatabaseStartup.NeedsNoDatabase(context.Request))
    {
        await next();
        return;
    }

    if (PublicSnapshot.FileFor(context.Request.Path) is not { } file)
    {
        // Public in the controllers, but not something visitors' browsers ask for (one event, the neighborhoods).
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (await snapshot.ReadAsync(file, context.RequestAborted) is { } content)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.Body.WriteAsync(content, context.RequestAborted);
        return;
    }

    // Not published yet (first start, or a file a new version added): the database answers this once, and the step
    // below publishes the snapshot.
    await next();
});

// Set the database up on the first request that needs it (not the contact form, not the health check), then
// refresh the public snapshot once, since it may be missing or older than the data (first start, a deploy).
// Once a day, events that were over more than a month ago are deleted first (Services/OldEvents.cs).
app.Use(async (context, next) =>
{
    if (!DatabaseStartup.NeedsNoDatabase(context.Request))
    {
        var firstUse = !database.IsReady;
        if (firstUse) await database.EnsureReadyAsync(context.RequestAborted);
        var cleanUp = oldEvents.ClaimToday();
        if (firstUse || cleanUp)
        {
            _ = Task.Run(async () =>
            {
                var deleted = cleanUp ? await oldEvents.TryDeleteAsync() : 0;
                if (firstUse || deleted > 0) await snapshot.TryPublishAsync();
            });
        }
    }
    await next();
});

// After an admin changes anything, rewrite the public snapshot that visitors' browsers read.
app.Use(async (context, next) =>
{
    await next();
    var method = context.Request.Method;
    if (snapshot.Enabled
        && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && context.Response.StatusCode < 300
        && context.User.IsInRole(AuthPolicies.AdminRole))
    {
        _ = Task.Run(() => snapshot.TryPublishAsync());
    }
});

app.MapControllers();

await app.RunAsync();
return 0;
