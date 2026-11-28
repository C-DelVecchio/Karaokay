using System.Diagnostics;
using Karaokay.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Proves the SQL Server resilience configuration (docs/ARCHITECTURE.md §7, Slice 6) retries the
/// Azure SQL auto-pause errors 40613 and 40197. A fault-injecting interceptor throws a real
/// <c>SqlException</c> with those numbers for the first two executions of the first query; the
/// configured strategy must let it through before the cumulative window elapses.
/// </summary>
[Collection(SqlServerSharedFixture.Name)]
public sealed class SqlServerRetryIntegrationTests
{
    private readonly SqlServerApiFixture _fixture;

    public SqlServerRetryIntegrationTests(SqlServerApiFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableTheory]
    [InlineData(40613)]
    [InlineData(40197)]
    public async Task FirstQueryAfterIdleSucceedsWithinTheConfiguredRetryWindow(int errorNumber)
    {
        Skip.If(_fixture.SkipReason is not null, _fixture.SkipReason ?? "Docker unavailable.");

        var interceptor = new TransientFaultInterceptor(errorNumber, failuresBeforeSuccess: 2);
        var options = new DbContextOptionsBuilder<KaraokayDbContext>()
            .UseSqlServer(
                _fixture.ConnectionString,
                sqlServer => SqlServerResilience.Configure(sqlServer))
            .AddInterceptors(interceptor)
            .Options;

        await using var database = new KaraokayDbContext(options);
        var stopwatch = Stopwatch.StartNew();
        var count = await database.Songs.CountAsync().ConfigureAwait(false);
        stopwatch.Stop();

        Assert.True(count >= 3, "The demo-song seed should be visible after the retries.");
        Assert.Equal(3, interceptor.Attempts);

        // First failure retries immediately; the second waits ~1 s (EF's (2^n - 1) shape).
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(800),
            $"The second retry should have waited about a second, but elapsed {stopwatch.Elapsed}.");
        Assert.True(
            stopwatch.Elapsed < SqlServerResilience.MinimumCumulativeRetryWindow(),
            $"The query took {stopwatch.Elapsed}, outside the configured retry window.");
    }
}
