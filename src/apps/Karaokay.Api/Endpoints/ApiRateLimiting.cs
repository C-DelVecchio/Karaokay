using Microsoft.AspNetCore.RateLimiting;

namespace Karaokay.Api.Endpoints;

/// <summary>
/// Single registration point for the API's per-IP fixed-window policies (docs/ARCHITECTURE.md §7).
/// Registering them together keeps one <see cref="RateLimitRejection"/> handler and avoids
/// order-dependent <c>AddRateLimiter</c> composition.
/// </summary>
public static class ApiRateLimiting
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            RateLimitRejection.Configure(options);

            options.AddPolicy(
                YouTubeRateLimiting.SearchPolicy,
                context => YouTubeRateLimiting.Partition(
                    context,
                    YouTubeRateLimiting.SearchPermitsPerMinute));
            options.AddPolicy(
                YouTubeRateLimiting.EnqueuePolicy,
                context => YouTubeRateLimiting.Partition(
                    context,
                    YouTubeRateLimiting.EnqueuePermitsPerMinute));
            options.AddPolicy(RoomRateLimiting.CreatePolicy, RoomRateLimiting.Partition);
        });
}
