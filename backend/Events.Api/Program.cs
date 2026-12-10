using System.Threading.RateLimiting;
using Events.Api.Auth;
using Events.Api.Controllers;
using Events.Api.Data;
using Events.Api.Services;
using Events.Api.Services.Bot;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

// ---------- Database ----------
builder.Services.AddDbContext<EventsDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Events")));

// ---------- Email (contact form) ----------
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.Section));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

// ---------- Event images (uploaded by admins, stored on disk) ----------
builder.Services.AddSingleton<EventImages>();

// ---------- Event bot: reads locations' events pages (and pasted posts) with Claude, saves events for review ----------
builder.Services.Configure<EventBotOptions>(builder.Configuration.GetSection(EventBotOptions.Section));
builder.Services.AddHttpClient<WebPageReader>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; LeonsQueerCalendarBot/1.0)");
});
builder.Services.AddHttpClient<ClaudeEventReader>(c => c.Timeout = TimeSpan.FromMinutes(3));
builder.Services.AddHttpClient(EventBot.ImageClient, c => c.Timeout = TimeSpan.FromSeconds(30));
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

// ---------- Rate limiting: per client IP ----------
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    // The contact form sends real email, so keep it to a handful of messages per visitor.
    options.AddPolicy(ContactController.RateLimitPolicy, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0,
            }));
});

var app = builder.Build();

// Create the database (and sample data in Development).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
    var created = db.Database.EnsureCreated();
    // Columns first: the other setup steps read whole Events rows, which fails while a mapped column is missing.
    RecurrenceSetup.Initialize(db);
    CategorySetup.Initialize(db, created);
    LocationSetup.Initialize(db, created);
    BotSetup.Initialize(db);
    // Again for EventSuggestions, in case BotSetup only just created that table on an older file.
    RecurrenceSetup.Initialize(db);
    // Sample events only for a brand-new local database, so clearing the calendar doesn't bring them back.
    if (app.Environment.IsDevelopment() && created)
    {
        SeedData.Initialize(db);
    }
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

app.MapControllers();

app.Run();
