extern alias ApiHost;

using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Boots the API with the real <c>selfhost</c> environment so <c>appsettings.selfhost.json</c>
/// supplies the production CORS allow-list (docs/ARCHITECTURE.md §7, Slice 6b).
/// </summary>
public sealed class SelfHostingIntegrationTests
{
    private const string PublicOrigin = "https://karaokay.delvserv.duckdns.org";

    [Fact]
    public async Task CorsPreflightAllowsThePublicOriginOnly()
    {
        using var factory = new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("selfhost");
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                // No database: this test only exercises the middleware order.
                builder.UseSetting("ConnectionStrings:Karaokay", string.Empty);
            });
        using var client = factory.CreateClient();

        using var allowed = await SendPreflightAsync(client, PublicOrigin);
        Assert.Equal(
            PublicOrigin,
            Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));

        using var foreign = await SendPreflightAsync(client, "https://foreign.example");
        Assert.False(foreign.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private static Task<HttpResponseMessage> SendPreflightAsync(HttpClient client, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/rooms");
        request.Headers.TryAddWithoutValidation("Origin", origin);
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client.SendAsync(request);
    }

    [Fact]
    public async Task WwwrootBundleIsServedWithSpaFallbackWhileApiAndHubsStay404()
    {
        var contentRoot = Path.Combine(
            Path.GetTempPath(),
            "karaokay-spa-" + Guid.NewGuid().ToString("N"));
        var wwwroot = Path.Combine(contentRoot, "wwwroot");
        Directory.CreateDirectory(wwwroot);

        try
        {
            // A published API carries its appsettings next to the binary; copy the source ones so
            // the host starts with the same configuration but a temporary content root.
            var apiProject = Path.Combine(
                RepoPaths.RepoRoot,
                "src",
                "apps",
                "Karaokay.Api");
            foreach (var appsettings in Directory.GetFiles(apiProject, "appsettings*.json"))
            {
                File.Copy(appsettings, Path.Combine(contentRoot, Path.GetFileName(appsettings)));
            }

            File.WriteAllText(
                Path.Combine(wwwroot, "index.html"),
                "<!doctype html><title>karaokay-spa</title>");

            using var factory = new WebApplicationFactory<ApiHost::Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseContentRoot(contentRoot);
                    builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                    builder.UseSetting("ConnectionStrings:Karaokay", string.Empty);
                });
            using var client = factory.CreateClient();

            using var stage = await client.GetAsync("/stage");
            Assert.Equal(HttpStatusCode.OK, stage.StatusCode);
            Assert.Equal(
                "text/html; charset=utf-8",
                stage.Content.Headers.ContentType?.ToString());
            Assert.Contains("karaokay-spa", await stage.Content.ReadAsStringAsync());

            using var api = await client.GetAsync("/api/does-not-exist");
            Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);

            using var hub = await client.GetAsync("/hubs/does-not-exist");
            Assert.Equal(HttpStatusCode.NotFound, hub.StatusCode);

            // Fallback matching is segment-boundary aware, so paths that merely share a prefix
            // with /api or /hubs are ordinary client routes and still receive the SPA shell.
            using var apiLookalike = await client.GetAsync("/apifoo");
            Assert.Equal(HttpStatusCode.OK, apiLookalike.StatusCode);
            Assert.Contains("karaokay-spa", await apiLookalike.Content.ReadAsStringAsync());

            using var hubsLookalike = await client.GetAsync("/hubsX");
            Assert.Equal(HttpStatusCode.OK, hubsLookalike.StatusCode);
            Assert.Contains("karaokay-spa", await hubsLookalike.Content.ReadAsStringAsync());

            using var apiUnknown = await client.GetAsync("/api/unknown");
            Assert.Equal(HttpStatusCode.NotFound, apiUnknown.StatusCode);

            using var hubsUnknown = await client.GetAsync("/hubs/unknown");
            Assert.Equal(HttpStatusCode.NotFound, hubsUnknown.StatusCode);

            // The fallback serves the shell only for GET/HEAD; other verbs on an unknown
            // extensionless path get an explicit 405 instead of index.html.
            using var wrongVerb = await client.PostAsync("/stage", content: null);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongVerb.StatusCode);

            // `{*path:nonfile}` deliberately rejects dotted paths, so an unknown `/foo.bar` is a
            // 404 rather than the shell (review N3). Pinned so a "simplification" fails loudly.
            using var dotted = await client.GetAsync("/foo.bar");
            Assert.Equal(HttpStatusCode.NotFound, dotted.StatusCode);
        }
        finally
        {
            Directory.Delete(contentRoot, recursive: true);
        }
    }
}
