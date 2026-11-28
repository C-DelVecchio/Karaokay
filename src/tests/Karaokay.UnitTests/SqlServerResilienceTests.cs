using Karaokay.Infrastructure.Persistence;

namespace Karaokay.UnitTests;

/// <summary>
/// Pins the Azure SQL auto-pause retry budget (docs/ARCHITECTURE.md §7, Slice 6). A paused database
/// can take up to 60 s to wake, so the configured backoff must cover at least that window.
/// </summary>
public sealed class SqlServerResilienceTests
{
    [Fact]
    public void ConfiguredRetryBudgetCoversTheFreeTierWakeWindow()
    {
        var window = SqlServerResilience.MinimumCumulativeRetryWindow();

        Assert.True(
            window >= TimeSpan.FromSeconds(60),
            $"The minimum cumulative retry window was {window}, below the 60 s auto-pause wake window.");
    }

    [Fact]
    public void ConfiguredBudgetMatchesEfCoresExponentialBackoffShape()
    {
        // 9 retries, 10 s cap: 0 + 1 + 3 + 7 + 10 + 10 + 10 + 10 + 10 = 61 s at the random
        // factor's lower bound (EF Core uses (2^n - 1) * (1 + rand(0, 0.1))).
        Assert.Equal(9, SqlServerResilience.MaxRetryCount);
        Assert.Equal(10, SqlServerResilience.MaxRetryDelaySeconds);
        Assert.Equal(
            TimeSpan.FromSeconds(61),
            SqlServerResilience.MinimumCumulativeRetryWindow());
    }

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 0)]
    [InlineData(2, 10, 1)]
    [InlineData(3, 10, 4)]
    [InlineData(4, 10, 11)]
    public void RetryWindowHelperFollowsTheDocumentedFormula(
        int retries,
        int capSeconds,
        int expectedSeconds)
    {
        var window = SqlServerResilience.MinimumCumulativeRetryWindow(
            retries,
            TimeSpan.FromSeconds(capSeconds));

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), window);
    }
}
