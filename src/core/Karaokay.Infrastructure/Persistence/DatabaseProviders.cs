namespace Karaokay.Infrastructure.Persistence;

/// <summary>
/// Configuration values for <c>Database:Provider</c> (docs/ARCHITECTURE.md §7, Slice 6). The
/// default is PostgreSQL everywhere; the public cloud profile selects SQL Server.
/// </summary>
public static class DatabaseProviders
{
    /// <summary>Configuration key holding the provider name.</summary>
    public const string ConfigurationKey = "Database:Provider";

    /// <summary>PostgreSQL via Npgsql (the default when the key is unset).</summary>
    public const string Postgres = "postgres";

    /// <summary>Azure SQL / SQL Server via Microsoft.EntityFrameworkCore.SqlServer.</summary>
    public const string SqlServer = "sqlserver";

    /// <summary>True when the configured provider name selects SQL Server.</summary>
    public static bool IsSqlServer(string? provider) =>
        string.Equals(provider, SqlServer, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the key is unset/blank (the PostgreSQL default) or names PostgreSQL.</summary>
    public static bool IsPostgres(string? provider) =>
        string.IsNullOrWhiteSpace(provider)
        || string.Equals(provider, Postgres, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for any value this build understands (including the unset default).</summary>
    public static bool IsKnown(string? provider) => IsPostgres(provider) || IsSqlServer(provider);
}
