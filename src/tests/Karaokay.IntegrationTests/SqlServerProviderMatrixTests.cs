namespace Karaokay.IntegrationTests;

/// <summary>Provider-matrix assertions against the SQL Server fixture.</summary>
[Collection(SqlServerSharedFixture.Name)]
public sealed class SqlServerProviderMatrixTests : ProviderMatrixTestsBase
{
    private readonly SqlServerApiFixture _fixture;

    public SqlServerProviderMatrixTests(SqlServerApiFixture fixture)
    {
        _fixture = fixture;
    }

    protected override IProviderApiFixture Fixture => _fixture;
}
