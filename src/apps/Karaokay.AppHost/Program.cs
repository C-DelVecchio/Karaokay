// Karaokay.AppHost — .NET Aspire self-host orchestrator.
// Starts PostgreSQL (persisted dev volume) and the API with a "Karaokay" connection string, which
// the API reads as ConnectionStrings:Karaokay (docs/ARCHITECTURE.md §2/§7, Slice 3).
// The API waits for the Karaokay database to be ready before starting, since EF Core migrations
// run at API startup (docs/ARCHITECTURE.md §2/§7, Slice 3).
// The Postgres password is a secret parameter with no committed value (Slice 6b review item M6).
// Set it once per machine with:
//   dotnet user-secrets set "Parameters:postgres-password" "<value>" \
//     --project src/apps/Karaokay.AppHost
// or supply it through the Aspire dashboard/input when prompted (the AppHost csproj carries a
// UserSecretsId, so the dashboard's user-secrets manager persists the value). The persisted
// `karaokay-postgres-data` volume keeps cluster credentials across runs, so after switching from
// the old committed literal delete that volume once (`docker volume rm karaokay-postgres-data`);
// otherwise the old role credentials survive on the volume and API migrations fail authentication.

var builder = DistributedApplication.CreateBuilder(args);

var postgresPassword = builder.AddParameter("postgres-password", secret: true);

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("karaokay-postgres-data")
    .WithPassword(postgresPassword);

var karaokayDatabase = postgres.AddDatabase("Karaokay");

builder.AddProject<Projects.Karaokay_Api>("api")
    .WithReference(karaokayDatabase)
    .WaitFor(karaokayDatabase)
    .WithHttpHealthCheck("/healthz");

builder.Build().Run();
