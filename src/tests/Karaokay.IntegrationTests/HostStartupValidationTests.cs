extern alias ApiHost;

using Karaokay.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Pins the startup validation in <c>Program.cs</c> that the Slice 6a review claimed was tested
/// (docs/ARCHITECTURE.md §7, Slice 6a; ADR-012 §3). Both throws happen while the builder is
/// configured, before any database access, so these tests run without Docker.
/// </summary>
public sealed class HostStartupValidationTests
{
    [Fact]
    public void CloudEnvironmentWithoutConnectionStringFailsFast()
    {
        using var factory = new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("cloud");
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                // The cloud profile must not degrade to in-memory rooms.
                builder.UseSetting("ConnectionStrings:Karaokay", string.Empty);
            });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "requires ConnectionStrings:Karaokay",
            FlattenMessages(exception));
    }

    [Fact]
    public void UnknownDatabaseProviderWithAConnectionStringFailsStartup()
    {
        using var factory = new WebApplicationFactory<ApiHost::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("MediaRoot", RepoPaths.DemoMediaRoot);
                // Never opened: the provider check throws before DbContext registration.
                builder.UseSetting(
                    "ConnectionStrings:Karaokay",
                    "Host=127.0.0.1;Database=karaokay;Username=test;Password=test");
                builder.UseSetting(DatabaseProviders.ConfigurationKey, "mysql");
            });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Unknown Database:Provider value 'mysql'",
            FlattenMessages(exception));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("postgres", true)]
    [InlineData("POSTGRES", true)]
    [InlineData("sqlserver", true)]
    [InlineData("SqlServer", true)]
    [InlineData("mysql", false)]
    [InlineData("postgresql", false)]
    public void ProviderValidationAcceptsTheDocumentedShapes(string? provider, bool known)
    {
        // The host-level check is exactly this predicate (Program.cs), and booting the accepted
        // shapes would require a live database, so the predicate is asserted directly.
        Assert.Equal(known, DatabaseProviders.IsKnown(provider));
    }

    private static string FlattenMessages(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(Environment.NewLine, messages);
    }
}
