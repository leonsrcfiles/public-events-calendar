using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace Events.Api.Services;

// How many requests the API accepts. Counted in memory, which works because Azure never runs more than one copy of
// the API (maxReplicas in infrastructure/main.bicep).
public static class RequestLimits
{
    public const int RequestsPerMinute = 120;
    public const int ContactPerVisitorPerHour = 5;

    // For all visitors together, so a botnet can't flood the inbox or get the Gmail account blocked for sending too much.
    public const int ContactTotalPerHour = 20;

    // Checked in this order, and a request that one limit refuses doesn't count for the ones after it: a single
    // visitor can use up their own contact messages, but not everybody's.
    public static PartitionedRateLimiter<HttpContext> Create() => PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            RateLimitPartition.GetFixedWindowLimiter(Visitor(ctx), _ => Window(RequestsPerMinute, TimeSpan.FromMinutes(1)))),
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => IsContactMessage(ctx)
            ? RateLimitPartition.GetFixedWindowLimiter(Visitor(ctx), _ => Window(ContactPerVisitorPerHour, TimeSpan.FromHours(1)))
            : RateLimitPartition.GetNoLimiter("")),
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => IsContactMessage(ctx)
            ? RateLimitPartition.GetFixedWindowLimiter("all", _ => Window(ContactTotalPerHour, TimeSpan.FromHours(1)))
            : RateLimitPartition.GetNoLimiter("")));

    private static FixedWindowRateLimiterOptions Window(int permits, TimeSpan window) =>
        new() { PermitLimit = permits, Window = window, QueueLimit = 0 };

    private static bool IsContactMessage(HttpContext ctx) =>
        HttpMethods.IsPost(ctx.Request.Method)
        && ctx.Request.Path.StartsWithSegments("/api/contact", StringComparison.OrdinalIgnoreCase);

    // The visitor's IP address. One IPv6 connection comes with a whole /64 block of addresses, so the block counts
    // as one visitor; otherwise switching address would get around the limits.
    private static string Visitor(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();

        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
