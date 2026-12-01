using System.Net;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Covers the AppHost half of review item M6 (docs/ARCHITECTURE.md §7, Slice 6b): the Postgres
/// password comes from a secret parameter with no committed literal, and a supplied value still
/// gets the API through EF migrations against a real PostgreSQL container. The boot test uses its
/// own data volume so it can neither be blocked by an existing developer cluster nor write its
/// test password into the developer's volume.
/// </summary>
public sealed class AppHostConfigurationTests
{
    // Pinned so restarts of the persisted test volume keep matching credentials.
    private const string TestPostgresPassword = "karaokay-apphost-test-password";

    // Never the development volume: see the class summary.
    private const string TestPostgresVolumeName = "karaokay-postgres-data-e2e-test";

    [Fact]
    public void PostgresPasswordParameterHasNoCommittedLiteral()
    {
        var sourcePath = Path.Combine(
            RepoPaths.RepoRoot,
            "src",
            "apps",
            "Karaokay.AppHost",
            "Program.cs");
        var source = File.ReadAllText(sourcePath);

        // A value argument would look like AddParameter("postgres-password", "<literal>" ...).
        Assert.DoesNotMatch(
            @"AddParameter\s*\(\s*""postgres-password""\s*,\s*""[^)]",
            source);
        Assert.Contains(@"AddParameter(""postgres-password"", secret: true)", source);
        Assert.Contains(@"AddPostgres(""postgres"")", source);
        Assert.Contains(
            @"builder.Configuration[""Postgres:DataVolumeName""] ?? ""karaokay-postgres-data""",
            source);
        Assert.Contains(".WithDataVolume(postgresDataVolume)", source);
        Assert.Contains(".WithPassword(postgresPassword)", source);
    }

    /// <summary>
    /// The test-builder configuration key reaches the app model, so the boot test below really
    /// uses its isolated volume instead of the developer's. Model construction needs no Docker.
    /// </summary>
    [Fact]
    public async Task TestBuilderSelectsAnIsolatedPostgresDataVolume()
    {
        var builder = await CreateAppHostBuilderAsync();
        builder.Configuration["Parameters:postgres-password"] = TestPostgresPassword;

        await using var app = await builder.BuildAsync();

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var postgres = model.Resources.Single(resource => resource.Name == "postgres");
        var mount = Assert.Single(
            postgres.Annotations.OfType<ContainerMountAnnotation>(),
            candidate => candidate.Type == ContainerMountType.Volume);
        Assert.Equal(TestPostgresVolumeName, mount.Source);
    }

    /// <summary>
    /// Boots the real AppHost with the password supplied the same way user secrets/Aspire input
    /// supply it. Startup runs EF migrations and demo seeding before the API serves /healthz, so a
    /// healthy API proves the supplied password authenticates against PostgreSQL.
    /// <para>
    /// This test uses <c>karaokay-postgres-data-e2e-test</c>, an isolated volume: it neither
    /// depends on nor modifies the developer's <c>karaokay-postgres-data</c> cluster.
    /// </para>
    /// </summary>
    [SkippableFact]
    public async Task ApiStartsWithTheSuppliedPostgresPassword()
    {
        DistributedApplication? app = null;
        try
        {
            try
            {
                var builder = await CreateAppHostBuilderAsync();
                builder.Configuration["Parameters:postgres-password"] = TestPostgresPassword;

                app = await builder.BuildAsync();
                await app.StartAsync();
            }
            catch (Exception exception) when (!IsContinuousIntegration())
            {
                // AppHost start pulls/starts the PostgreSQL container, so a missing Docker daemon
                // surfaces here. CI sets CI=true and hard-fails instead. Dispose any partially
                // started application before skipping so its containers do not leak.
                if (app is not null)
                {
                    await app.DisposeAsync();
                    app = null;
                }

                Skip.If(
                    true,
                    "Docker/Aspire could not start the AppHost (the PostgreSQL container needs Docker). "
                    + $"Start Docker and re-run. Details: {exception.Message}");
                return;
            }

            using var client = app.CreateHttpClient("api");
            var deadline = DateTime.UtcNow.AddMinutes(5);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using var response = await client.GetAsync("/healthz");
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                    // The API endpoint is still coming up.
                }
                catch (TaskCanceledException)
                {
                    // Health request timed out; retry until the deadline.
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            Assert.Fail(
                "The API did not report /healthz healthy within five minutes. If this machine "
                + "has an old cluster on the test volume, delete it once "
                + "(docker volume rm karaokay-postgres-data-e2e-test) and re-run.");
        }
        finally
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Creates the AppHost builder with the isolated volume selected. The AppHost reads its own
    /// configuration while it builds the app model inside <c>CreateAsync</c>, so the override must
    /// be present before that call; the double-underscore environment key is the standard
    /// configuration-provider form of <c>Postgres:DataVolumeName</c>. It is restored immediately
    /// because the model has already captured the value.
    /// </summary>
    private static async Task<IDistributedApplicationTestingBuilder> CreateAppHostBuilderAsync()
    {
        Environment.SetEnvironmentVariable(
            "Postgres__DataVolumeName",
            TestPostgresVolumeName);
        try
        {
            return await DistributedApplicationTestingBuilder
                .CreateAsync<Projects.Karaokay_AppHost>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("Postgres__DataVolumeName", null);
        }
    }

    private static bool IsContinuousIntegration() =>
        string.Equals(
            Environment.GetEnvironmentVariable("CI"),
            "true",
            StringComparison.OrdinalIgnoreCase);
}
