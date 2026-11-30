extern alias ApiHost;

using System.Net.Http.Json;
using ApiRooms = ApiHost::Karaokay.Api.Endpoints.RoomsEndpoints;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using QRCoder;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Guards the QR payload contract: phone cameras require an absolute URL, while a configured
/// <c>PublicBaseUrl</c> must always take precedence. The middleware cases boot the real API and
/// byte-compare the rendered PNG against a locally encoded URL, so the test pins the encoded URL
/// without adding an endpoint seam (docs/ARCHITECTURE.md §7, Slice 6b).
/// </summary>
public sealed class QrJoinUrlTests
{
    private const string PublicHost = "karaokay.delvserv.duckdns.org";

    [Theory]
    [InlineData(null, "http", "127.0.0.1:5255", "http://127.0.0.1:5255/remote?code=ABCD")]
    [InlineData("", "https", "stage.local:7120", "https://stage.local:7120/remote?code=ABCD")]
    [InlineData("   ", "http", "localhost", "http://localhost/remote?code=ABCD")]
    [InlineData("https://karaokay.example", "http", "localhost", "https://karaokay.example/remote?code=ABCD")]
    [InlineData("https://karaokay.example/", "http", "localhost", "https://karaokay.example/remote?code=ABCD")]
    public void BuildJoinUrlProducesAnAbsoluteScannableUrl(
        string? publicBaseUrl,
        string scheme,
        string host,
        string expected)
    {
        var actual = ApiRooms.BuildJoinUrl(publicBaseUrl, scheme, host, "ABCD");

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task TrustedForwardedHeadersProduceThePublicJoinUrl()
    {
        using var factory = CreateFactory(publicBaseUrl: string.Empty, trustLoopbackProxy: true);
        using var client = factory.CreateClient();

        var code = await CreateRoomAsync(client);
        var png = await GetQrAsync(client, code, withForwardedHeaders: true);

        Assert.Equal(
            EncodeQrPng($"https://{PublicHost}/remote?code={code}"),
            png);
    }

    [Fact]
    public async Task ConfiguredPublicBaseUrlWinsOverForwardedHeaders()
    {
        using var factory = CreateFactory(
            publicBaseUrl: "https://stage.example",
            trustLoopbackProxy: true);
        using var client = factory.CreateClient();

        var code = await CreateRoomAsync(client);
        var png = await GetQrAsync(client, code, withForwardedHeaders: true);

        Assert.Equal(
            EncodeQrPng($"https://stage.example/remote?code={code}"),
            png);
    }

    [Fact]
    public async Task ForwardedHeadersAreIgnoredWhenNoProxyIsTrusted()
    {
        // ForwardedHeaders:KnownProxies is unset, so Program registers no middleware at all and the
        // request host/scheme are used verbatim. TestServer's base address is http://localhost.
        using var factory = CreateFactory(publicBaseUrl: string.Empty, trustLoopbackProxy: false);
        using var client = factory.CreateClient();

        var code = await CreateRoomAsync(client);
        var png = await GetQrAsync(client, code, withForwardedHeaders: true);

        Assert.Equal(
            EncodeQrPng($"http://localhost/remote?code={code}"),
            png);
    }

    private static WebApplicationFactory<ApiHost::Program> CreateFactory(
        string publicBaseUrl,
        bool trustLoopbackProxy) =>
        new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                // Empty connection string = no DbContext registration; rooms stay in the in-memory
                // RoomRegistry, so this suite needs no Docker.
                builder.UseSetting("ConnectionStrings:Karaokay", string.Empty);
                builder.UseSetting("PublicBaseUrl", publicBaseUrl);

                if (trustLoopbackProxy)
                {
                    builder.UseSetting("ForwardedHeaders:KnownProxies:0", "127.0.0.1");
                }
            });

    private static async Task<string> CreateRoomAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/rooms", content: null).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var room = await response
            .Content
            .ReadFromJsonAsync<CreateRoomResponse>()
            .ConfigureAwait(false);
        return Assert.IsType<CreateRoomResponse>(room).Code;
    }

    private static async Task<byte[]> GetQrAsync(
        HttpClient client,
        string code,
        bool withForwardedHeaders)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{code}/qr");
        if (withForwardedHeaders)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.10");
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", PublicHost);
        }

        using var response = await client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Encodes the expected URL with the same QRCoder settings the endpoint uses (ECC level Q,
    /// ten-pixel modules, default quiet zones). QRCoder's PNG output is deterministic.
    /// </summary>
    private static byte[] EncodeQrPng(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(10);
    }

    private sealed record CreateRoomResponse(string Code, string RoomId);
}
