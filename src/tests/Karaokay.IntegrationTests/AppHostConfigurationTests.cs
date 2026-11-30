using System.Net;
using Aspire.Hosting;
using Aspire.Hosting.Testing;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Covers the AppHost half of review item M6 (docs/ARCHITECTURE.md §7, Slice 6b): the Postgres
/// password comes from a secret parameter with no committed literal, and a supplied value still
/// gets the API through EF migrations against a real PostgreSQL container.
/// </summary>
public sealed class AppHostConfigurationTests
{
    // Pinned so restarts of the persisted karaokay-postgres-data volume keep matching credentials.
    private const string TestPostgresPassword = "karaokay-apphost-test-password";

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
        Assert.Contains(@".WithDataVolume(""karaokay-postgres-data"")", source);
        Assert.Contains(".WithPassword(postgresPassword)", source);
    }

    /// <summary>
    /// Boots the real AppHost with the password supplied the same way user secrets/Aspire input
    /// supply it. Startup runs EF migrations and demo seeding before the API serves /healthz, so a
    /// healthy API proves the supplied password authenticates against PostgreSQL.
    /// <para>
    /// The AppHost persists <c>karaokay-postgres-data</c> across runs. On a developer machine that
    /// already ran the old committed literal, delete that volume once
    /// (<c>docker volume rm karaokay-postgres-data</c>) before this test can pass: the old cluster
    /// credentials otherwise survive and migrations fail authentication.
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
                var builder = await DistributedApplicationTestingBuilder
                    .CreateAsync<Projects.Karaokay_AppHost>();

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
                + "previously used the committed Postgres literal, delete the persisted volume "
                + "once (docker volume rm karaokay-postgres-data) and re-run.");
        }
        finally
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }
        }
    }

    private static bool IsContinuousIntegration() =>
        string.Equals(
            Environment.GetEnvironmentVariable("CI"),
            "true",
            StringComparison.OrdinalIgnoreCase);
}
