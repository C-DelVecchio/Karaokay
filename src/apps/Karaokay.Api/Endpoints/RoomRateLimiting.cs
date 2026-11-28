using System.Threading.RateLimiting;
using Karaokay.Api.Features;
using Microsoft.Extensions.Options;

namespace Karaokay.Api.Endpoints;

/// <summary>
/// Per-IP fixed-window limit for <c>POST /api/rooms</c> (docs/ARCHITECTURE.md §7, Slice 6). Room
/// creation is unauthenticated and writes a row plus an in-memory registry entry, so it needs the
/// same abuse bound as the YouTube surface. Limits come from <see cref="RoomRateLimitOptions"/>; a
/// non-positive permit limit disables the policy.
/// </summary>
public static class RoomRateLimiting
{
    /// <summary>Policy name applied to <c>POST /api/rooms</c>.</summary>
    public const string CreatePolicy = "rooms-create";

    /// <summary>Builds the partition for the configured room-creation limit.</summary>
    internal static RateLimitPartition<string> Partition(HttpContext context)
    {
        var options = context.RequestServices
            .GetRequiredService<IOptions<RoomRateLimitOptions>>()
            .Value;

        if (!options.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("rooms-create-disabled");
        }

        if (context.Connection.RemoteIpAddress is not { } remoteIp)
        {
            return RateLimitPartition.GetNoLimiter("no-remote-ip");
        }

        return RateLimitPartition.GetFixedWindowLimiter(
            remoteIp.ToString(),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.PermitLimit,
                Window = options.Window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    }
}
