using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Karaokay.Infrastructure.Persistence;

/// <summary>
/// Retry tuning for the Azure SQL free-tier auto-pause window (docs/ARCHITECTURE.md §7, Slice 6).
/// An idle database can take 30-60 s to wake, and the first statements issued during the wake fail
/// with transient errors (40613/40197). EF Core's default transient-error set already includes
/// both, so the only change needed is a delay budget that outlasts the wake window.
/// </summary>
/// <remarks>
/// EF Core's delay before retry <c>n</c> (zero-based) is
/// <c>min((2^n - 1) * (1 + rand(0, 0.1)) seconds, maxDelay)</c>. With <see cref="MaxRetryCount"/>
/// retries and a <see cref="MaxRetryDelaySeconds"/> cap the minimum cumulative window is therefore
/// <c>sum(n=0..MaxRetryCount-1, min(2^n - 1, cap))</c>. The values below yield 61 s, just past the
/// documented 60 s upper bound of the wake window.
/// </remarks>
public static class SqlServerResilience
{
    /// <summary>Number of retries after the initial attempt (10 total attempts).</summary>
    public const int MaxRetryCount = 9;

    /// <summary>Per-retry delay cap, in seconds.</summary>
    public const int MaxRetryDelaySeconds = 10;

    /// <summary>Maximum delay between retries.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(MaxRetryDelaySeconds);

    /// <summary>Configured retry count for the SQL Server provider options.</summary>
    public static void Configure(SqlServerDbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.EnableRetryOnFailure(
            maxRetryCount: MaxRetryCount,
            maxRetryDelay: MaxRetryDelay,
            errorNumbersToAdd: null);
    }

    /// <summary>
    /// Minimum cumulative delay window produced by <see cref="MaxRetryCount"/> retries capped at
    /// <see cref="MaxRetryDelay"/>, using EF Core's exponential backoff shape with the random factor
    /// fixed at its lower bound (1.0). This is the fastest the strategy can exhaust its budget.
    /// </summary>
    public static TimeSpan MinimumCumulativeRetryWindow() =>
        MinimumCumulativeRetryWindow(MaxRetryCount, MaxRetryDelay);

    /// <summary>
    /// Computes the minimum cumulative retry window for an arbitrary retry count and delay cap using
    /// EF Core's documented backoff shape (see the type remarks).
    /// </summary>
    public static TimeSpan MinimumCumulativeRetryWindow(int maxRetryCount, TimeSpan maxRetryDelay)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetryCount);
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetryDelay.TotalMilliseconds);

        var totalMilliseconds = 0.0;
        for (var retry = 0; retry < maxRetryCount; retry++)
        {
            var exponentialSeconds = Math.Pow(2, retry) - 1.0;
            totalMilliseconds += Math.Min(
                exponentialSeconds * 1000.0,
                maxRetryDelay.TotalMilliseconds);
        }

        return TimeSpan.FromMilliseconds(totalMilliseconds);
    }
}
