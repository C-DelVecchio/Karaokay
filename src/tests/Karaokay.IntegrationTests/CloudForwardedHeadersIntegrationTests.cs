extern alias ApiHost;

using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Karaokay.IntegrationTests;

/// <summary>
/// The cloud deployment enables ACA's hosting-level forwarded headers with
/// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c> instead of the self-host profile's explicit
/// <c>ForwardedHeaders:KnownProxies</c> list (docs/ARCHITECTURE.md §7, ADR-012 §4). These tests pin
/// the security property the deployment relies on: the limiter partitions on the rightmost
/// <c>X-Forwarded-For</c> entry (ACA appends the true client IP), so a client-supplied spoofed
/// entry cannot pick a bucket; and without the flag the header is ignored entirely.
/// </summary>
public sealed class CloudForwardedHeadersIntegrationTests
{
    private const string RealClientIp = "203.0.113.5";
    private const string OtherRealClientIp = "203.0.113.6";

    [Fact]
    public async Task AcaForwardedHeadersPartitionTheLimiterOnTheRightmostEntry()
    {
        using var factory = CreateFactory(enableAcaForwardedHeaders: true);
        using var client = factory.CreateClient();
        var permitLimit = new ApiHost::Karaokay.Api.Features.RoomRateLimitOptions().PermitLimit;

        // Every request carries a different spoofed left entry but the same rightmost entry, which
        // is the only one ACA's ForwardLimit=1 middleware consumes.
        for (var index = 0; index < permitLimit; index++)
        {
            using var response = await CreateRoomAsync(
                client,
                $"10.0.0.{index + 1}, {RealClientIp}",
                simulatedRemoteIp: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // A fresh spoofed left entry must not open a new bucket.
        using (var rejected = await CreateRoomAsync(
            client,
            $"192.0.2.{permitLimit + 1}, {RealClientIp}",
            simulatedRemoteIp: null))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        }

        // A different rightmost entry is a different real client.
        using var other = await CreateRoomAsync(
            client,
            $"192.0.2.200, {OtherRealClientIp}",
            simulatedRemoteIp: null);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task WithoutTheAcaFlagForwardedForIsIgnored()
    {
        using var factory = CreateFactory(
            enableAcaForwardedHeaders: false,
            withTestRemoteIpFilter: true);
        using var client = factory.CreateClient();
        var permitLimit = new ApiHost::Karaokay.Api.Features.RoomRateLimitOptions().PermitLimit;

        // The remote IP is fixed by the test-only startup filter; the forwarded header keeps
        // advertising a new client on every request and must be ignored.
        for (var index = 0; index < permitLimit; index++)
        {
            using var response = await CreateRoomAsync(
                client,
                $"198.51.100.{index + 1}, 203.0.113.{100 + index}",
                simulatedRemoteIp: "192.0.2.77");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var rejected = await CreateRoomAsync(
            client,
            "198.51.100.250, 203.0.113.250",
            simulatedRemoteIp: "192.0.2.77");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    }

    private static WebApplicationFactory<ApiHost::Program> CreateFactory(
        bool enableAcaForwardedHeaders,
        bool withTestRemoteIpFilter = false) =>
        new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                // No database: room creation stays in the in-memory RoomRegistry, so this suite
                // runs locally without Docker.
                builder.UseSetting("ConnectionStrings:Karaokay", string.Empty);

                if (enableAcaForwardedHeaders)
                {
                    // The host-configuration key ASPNETCORE_FORWARDEDHEADERS_ENABLED maps to. Setting
                    // it per host keeps this test out of the process-wide environment.
                    builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true");
                }

                if (withTestRemoteIpFilter)
                {
                    builder.ConfigureTestServices(services =>
                        services.AddSingleton<IStartupFilter, RemoteIpTestStartupFilter>());
                }
            });

    private static Task<HttpResponseMessage> CreateRoomAsync(
        HttpClient client,
        string forwardedFor,
        string? simulatedRemoteIp)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/rooms");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        if (simulatedRemoteIp is not null)
        {
            request.Headers.TryAddWithoutValidation(
                RemoteIpTestStartupFilter.HeaderName,
                simulatedRemoteIp);
        }

        return client.SendAsync(request);
    }
}
