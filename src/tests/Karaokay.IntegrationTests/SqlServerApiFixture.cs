extern alias ApiHost;

using Karaokay.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.MsSql;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Starts a real SQL Server container and boots the API against it with
/// <c>Database:Provider=sqlserver</c>, so tests exercise the SQL Server migration set and the
/// Azure SQL retry tuning. When Docker is unavailable the fixture records <see cref="SkipReason"/>
/// and every test skips instead of failing a developer laptop; CI still hard-fails.
/// </summary>
public sealed class SqlServerApiFixture : IAsyncLifetime, IProviderApiFixture
{
    private const string Image = "mcr.microsoft.com/mssql/server:2022-latest";

    // SQL Server's SA password policy requires upper/lower/digit/symbol and at least 8 characters.
    private const string SaPassword = "Karaokay_Test!2026";

    private MsSqlContainer? _container;
    private WebApplicationFactory<ApiHost::Program>? _factory;
    private WebApplicationFactory<ApiHost::Program>? _cloudFactory;

    /// <summary>Non-null when the environment cannot run the container; tests must skip.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>Provider name used by the shared matrix tests.</summary>
    public string Provider => DatabaseProviders.SqlServer;

    /// <summary>The API factory with its connection string pointed at the container.</summary>
    public WebApplicationFactory<ApiHost::Program> Factory =>
        _factory ?? throw new InvalidOperationException(
            SkipReason ?? "The SQL Server fixture has not been initialized.");

    /// <summary>
    /// Second host booted with the <c>cloud</c> environment against the same database, used by the
    /// cloud-isolation test to load <c>appsettings.cloud.json</c> unchanged.
    /// </summary>
    public WebApplicationFactory<ApiHost::Program> CloudFactory =>
        _cloudFactory ?? throw new InvalidOperationException(
            SkipReason ?? "The SQL Server fixture has not been initialized.");

    /// <summary>Connection string of the backing container.</summary>
    public string ConnectionString =>
        _container?.GetConnectionString() ?? throw new InvalidOperationException(
            SkipReason ?? "The SQL Server fixture has not been initialized.");

    public async Task InitializeAsync()
    {
        try
        {
            _container = new MsSqlBuilder(Image)
                .WithDatabase("karaokay_tests")
                .WithPassword(SaPassword)
                .Build();

            await _container.StartAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (string.Equals(
                    Environment.GetEnvironmentVariable("CI"),
                    "true",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Docker is required for the SQL Server integration suite but the container could " +
                    "not start. CI sets CI=true, so this is a hard failure instead of a skip. " +
                    $"Start Docker (or fix the runner) and re-run. Details: {exception.Message}",
                    exception);
            }

            SkipReason =
                "Docker is unavailable, so the SQL Server Testcontainers suite is skipped. " +
                $"Start Docker/colima and re-run. Details: {exception.Message}";

            if (_container is not null)
            {
                await _container.DisposeAsync().ConfigureAwait(false);
                _container = null;
            }

            return;
        }

        _factory = CreateFactory(environment: null);
        _cloudFactory = CreateFactory(environment: "cloud");

        await RequireHealthyAsync(_factory).ConfigureAwait(false);
        await RequireHealthyAsync(_cloudFactory).ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
        if (_cloudFactory is not null)
        {
            await _cloudFactory.DisposeAsync().ConfigureAwait(false);
            _cloudFactory = null;
        }

        if (_factory is not null)
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
            _factory = null;
        }

        if (_container is not null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
            _container = null;
        }
    }

    private WebApplicationFactory<ApiHost::Program> CreateFactory(string? environment) =>
        new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                if (environment is not null)
                {
                    builder.UseEnvironment(environment);
                }

                builder.UseSetting("ConnectionStrings:Karaokay", _container!.GetConnectionString());
                builder.UseSetting(DatabaseProviders.ConfigurationKey, DatabaseProviders.SqlServer);
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        // The cloud host reads these from appsettings.cloud.json; the normal host
                        // starts with YouTube off, like the PostgreSQL fixture.
                        ["Features:EnableYouTubeIngestion"] = "false",
                    }));
            });

    private static async Task RequireHealthyAsync(
        WebApplicationFactory<ApiHost::Program> factory)
    {
        // CreateClient starts the host: migrations + demo-song seeding run here before any test.
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/healthz").ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}
