using Karaokay.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Karaokay.Migrations.SqlServer;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> to scaffold this assembly's migration set. It exists
/// here (rather than only in Infrastructure) so the migrations project can be both the target and
/// the startup project: EF discovers design-time factories in the startup assembly.
/// </summary>
public sealed class SqlServerMigrationsDbContextFactory : IDesignTimeDbContextFactory<KaraokayDbContext>
{
    private const string DesignTimeConnectionString =
        "Server=localhost,1433;Database=karaokay;User Id=sa;Password=Your_password123;" +
        "TrustServerCertificate=True";

    public KaraokayDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("KARAOKAY_DESIGN_CONNECTION")
            ?? DesignTimeConnectionString;

        var options = new DbContextOptionsBuilder<KaraokayDbContext>()
            .UseSqlServer(
                connectionString,
                sqlServer =>
                {
                    sqlServer.MigrationsAssembly(
                        typeof(SqlServerMigrationsDbContextFactory).Assembly.GetName().Name);
                    SqlServerResilience.Configure(sqlServer);
                })
            .Options;

        return new KaraokayDbContext(options);
    }
}
