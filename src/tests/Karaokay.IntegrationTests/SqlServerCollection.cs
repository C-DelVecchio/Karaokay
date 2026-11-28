namespace Karaokay.IntegrationTests;

/// <summary>
/// Shares one SQL Server container across the provider-matrix, cloud-isolation, and retry test
/// classes instead of starting a container per class.
/// </summary>
[CollectionDefinition(Name)]
public sealed class SqlServerSharedFixture : ICollectionFixture<SqlServerApiFixture>
{
    public const string Name = "sqlserver-container";
}
