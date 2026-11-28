extern alias ApiHost;

using System.Net;

namespace Karaokay.IntegrationTests;

/// <summary>
/// End-to-end coverage for the per-IP room-creation limit (docs/ARCHITECTURE.md §7, Slice 6). Reuses
/// <see cref="YouTubeApiFixture"/> because it installs the test-only remote-IP startup filter; the
/// limiter itself is provider-agnostic.
/// </summary>
public sealed class RoomRateLimitIntegrationTests : IClassFixture<YouTubeApiFixture>
{
    private const string SimulatedIp = "198.51.100.77";

    private readonly YouTubeApiFixture _fixture;

    public RoomRateLimitIntegrationTests(YouTubeApiFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task ExceedingTheCreationWindowReturns429WithRetryAfter()
    {
        Skip.If(_fixture.SkipReason is not null, _fixture.SkipReason ?? "Docker unavailable.");

        using var http = _fixture.Factory.CreateClient();
        HttpResponseMessage? rejected = null;
        var created = new List<HttpStatusCode>();

        var permitLimit = new ApiHost::Karaokay.Api.Features.RoomRateLimitOptions().PermitLimit;
        for (var index = 0; index <= permitLimit; index++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/rooms");
            request.Headers.Add(RemoteIpTestStartupFilter.HeaderName, SimulatedIp);

            var response = await http.SendAsync(request).ConfigureAwait(false);
            if (index < permitLimit)
            {
                created.Add(response.StatusCode);
                response.Dispose();
                continue;
            }

            rejected = response;
        }

        Assert.Equal(permitLimit, created.Count);
        Assert.All(created, status => Assert.Equal(HttpStatusCode.OK, status));

        Assert.NotNull(rejected);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected!.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        var retryAfter = rejected.Headers.RetryAfter!;
        Assert.True(
            retryAfter.Delta > TimeSpan.Zero || retryAfter.Date > DateTimeOffset.UtcNow,
            "A 429 from the fixed window must advertise when to retry.");

        var body = await rejected.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.Contains("Too many room creations", body);
        rejected.Dispose();
    }
}
