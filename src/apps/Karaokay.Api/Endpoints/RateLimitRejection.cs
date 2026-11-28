using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Karaokay.Api.Endpoints;

/// <summary>
/// Shared 429 response for the per-IP API policies. Both the YouTube and room-creation limiters
/// register the same handler so their behavior (status, <c>Retry-After</c>, ProblemDetails) cannot
/// drift by registration order.
/// </summary>
internal static class RateLimitRejection
{
    public static void Configure(RateLimiterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.OnRejected = async (context, cancellationToken) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(
                        retryAfter.TotalSeconds)
                    .ToString(CultureInfo.InvariantCulture);
            }

            // Select the wording from the rate-limit policy itself, not from the request path: a
            // proxy or route change must not silently change the 429 contract.
            var policyName = context
                .HttpContext
                .GetEndpoint()?
                .Metadata
                .GetMetadata<EnableRateLimitingAttribute>()?
                .PolicyName;
            var roomCreation = string.Equals(
                policyName,
                RoomRateLimiting.CreatePolicy,
                StringComparison.Ordinal);

            await Results.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests,
                    title: roomCreation ? "Too many room creations" : "Too many YouTube requests",
                    detail: roomCreation
                        ? "You are creating rooms too quickly. Wait a few minutes and try again."
                        : "You are doing that too often. Wait a minute and try again.")
                .ExecuteAsync(context.HttpContext)
                .ConfigureAwait(false);
        };
    }
}
