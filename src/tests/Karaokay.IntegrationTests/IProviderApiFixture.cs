extern alias ApiHost;

using Microsoft.AspNetCore.Mvc.Testing;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Minimal contract shared by the PostgreSQL and SQL Server fixtures so the provider-matrix tests can
/// run the same assertions against either database.
/// </summary>
public interface IProviderApiFixture
{
    /// <summary>Non-null when Docker is unavailable; tests must skip.</summary>
    string? SkipReason { get; }

    /// <summary>The booted API host.</summary>
    WebApplicationFactory<ApiHost::Program> Factory { get; }

    /// <summary>Connection string of the backing container.</summary>
    string ConnectionString { get; }

    /// <summary>Provider name (<c>postgres</c> or <c>sqlserver</c>).</summary>
    string Provider { get; }
}
