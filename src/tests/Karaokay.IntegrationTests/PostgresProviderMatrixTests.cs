namespace Karaokay.IntegrationTests;

/// <summary>Provider-matrix assertions against the PostgreSQL fixture.</summary>
public sealed class PostgresProviderMatrixTests
    : ProviderMatrixTestsBase, IClassFixture<PostgresApiFixture>
{
    private readonly PostgresApiFixture _fixture;

    public PostgresProviderMatrixTests(PostgresApiFixture fixture)
    {
        _fixture = fixture;
    }

    protected override IProviderApiFixture Fixture => _fixture;
}
