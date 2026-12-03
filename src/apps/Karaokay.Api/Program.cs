// Karaokay.Api — ASP.NET Core host (Minimal APIs + SignalR).
// Slice 3 adds persistence, the room/queue core, the typed stage hub, and OpenAPI document
// generation. See docs/ARCHITECTURE.md §4.2/§4.3/§7.

using System.Net;
using Karaokay.Api.Endpoints;
using Karaokay.Api.Features;
using Karaokay.Api.Hubs;
using Karaokay.Application.Downloads;
using Karaokay.Infrastructure.MediaIngest;
using Karaokay.Infrastructure.Persistence;
using Karaokay.ServiceDefaults;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddKaraokayServiceDefaults();

builder.Services.Configure<MediaLibraryOptions>(builder.Configuration);
builder.Services.Configure<FeatureOptions>(
    builder.Configuration.GetSection(FeatureOptions.SectionName));
builder.Services
    .AddOptions<RoomLifecycleOptions>()
    .Bind(builder.Configuration.GetSection(RoomLifecycleOptions.SectionName))
    .Validate(
        options => options.JoinedRoomIdleMinutes > 0,
        "RoomLifecycle:JoinedRoomIdleMinutes must be positive.")
    .Validate(
        options => options.NeverJoinedRoomIdleMinutes > 0,
        "RoomLifecycle:NeverJoinedRoomIdleMinutes must be positive.")
    .Validate(
        options => options.SweepIntervalSeconds > 0,
        "RoomLifecycle:SweepIntervalSeconds must be positive.")
    .ValidateOnStart();
builder.Services
    .AddOptions<QueueOptions>()
    .Bind(builder.Configuration.GetSection(QueueOptions.SectionName))
    .ValidateOnStart();
builder.Services
    .AddOptions<RoomRateLimitOptions>()
    .Bind(builder.Configuration.GetSection(RoomRateLimitOptions.SectionName))
    .Validate(
        options => options.WindowMinutes > 0,
        "RoomRateLimit:WindowMinutes must be positive; set PermitLimit <= 0 to disable the policy.")
    .ValidateOnStart();
builder.Services.Configure<YtDlpOptions>(
    builder.Configuration.GetSection(YtDlpOptions.SectionName));
builder.Services.AddSingleton<MediaLibrary>();
builder.Services.AddSingleton<SongCatalog>();
builder.Services.AddSingleton<RoomRegistry>();
builder.Services.AddSingleton<RoomService>();
builder.Services.AddSingleton<QueueService>();
builder.Services.AddSingleton<IYouTubeService, YtDlpClient>();
builder.Services.AddSingleton<IMediaCodecProbe, FfprobeMediaCodecProbe>();
builder.Services.AddSingleton<DownloadJobChannel>();
builder.Services.AddSingleton<DownloadJobCoordinator>();
builder.Services.AddSingleton<YouTubeIngestionService>();
builder.Services.AddHostedService<MediaDownloadWorker>();

// Single-writer playback authority (docs/ARCHITECTURE.md §5.1): the hub enqueues RoomCommands and
// this hosted service is the only component that applies playback transitions. Exposed as both a
// singleton (so the hub can enqueue) and a hosted service (so it actually runs).
builder.Services.AddSingleton<PlaybackAuthority>();
builder.Services.AddHostedService(static services => services.GetRequiredService<PlaybackAuthority>());
builder.Services.AddSingleton<RoomRehydrator>();

// Idle-room reclamation (docs/ARCHITECTURE.md §7, Slice 6): closes participant-less rooms past
// their idle budget and evicts them, freeing the code through the filtered unique index.
builder.Services.AddHostedService<RoomGarbageCollector>();

builder.Services.AddSignalR();
builder.Services.AddOpenApi();
builder.Services.AddApiRateLimiting();

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()
    ?? ["http://localhost:5173", "http://127.0.0.1:5173"];

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

var connectionString = builder.Configuration.GetConnectionString("Karaokay");
var databaseProvider = builder.Configuration[DatabaseProviders.ConfigurationKey];

// The public cloud profile is never a DB-less demo: refuse to boot with an empty connection string
// (the container supplies it through ConnectionStrings__Karaokay). This turns a silent partial
// deployment into an immediate, actionable startup failure.
if (builder.Environment.IsEnvironment("cloud") && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "The 'cloud' hosting environment requires ConnectionStrings:Karaokay. Set "
        + "ConnectionStrings__Karaokay in the deployment; refusing to start without a database.");
}

// A typo in Database:Provider must fail loudly when a database is configured; unset keeps the
// PostgreSQL default.
if (!string.IsNullOrWhiteSpace(connectionString) && !DatabaseProviders.IsKnown(databaseProvider))
{
    throw new InvalidOperationException(
        $"Unknown {DatabaseProviders.ConfigurationKey} value '{databaseProvider}'. Supported values "
        + $"are '{DatabaseProviders.Postgres}' and '{DatabaseProviders.SqlServer}', or leave the key "
        + "unset for the PostgreSQL default.");
}

if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContext<KaraokayDbContext>(options =>
    {
        if (DatabaseProviders.IsSqlServer(databaseProvider))
        {
            // The SQL Server migration set lives in its own assembly: EF filters migrations only by
            // context type, so a second set in the Infrastructure assembly would collide with the
            // PostgreSQL history (docs/ARCHITECTURE.md §7, Slice 6).
            options.UseSqlServer(
                connectionString,
                sqlServer =>
                {
                    sqlServer.MigrationsAssembly(KaraokayDbContextFactory.SqlServerMigrationsAssembly);
                    SqlServerResilience.Configure(sqlServer);
                });
        }
        else
        {
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsAssembly(
                    typeof(KaraokayDbContext).Assembly.GetName().Name));
        }
    });
}

// Reverse-proxy awareness (docs/ARCHITECTURE.md §7, Slice 6b): trust X-Forwarded-* only from the
// configured NPM LXC IPs. An empty list leaves the middleware out entirely, so direct dev/test
// requests keep their own scheme/host/remote IP and nothing is trusted implicitly.
var knownProxies = builder.Configuration
    .GetSection("ForwardedHeaders:KnownProxies")
    .Get<string[]>()
    ?? [];

if (knownProxies.Length > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        // Start from an empty trust list instead of ASP.NET Core's default loopback entries, then
        // add only the operator-configured proxies. Never trust KnownProxies/KnownNetworks = any.
        // KnownNetworks is obsolete on .NET 10; KnownIPNetworks is its replacement list.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor
            | ForwardedHeaders.XForwardedProto
            | ForwardedHeaders.XForwardedHost;

        foreach (var proxy in knownProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }
    });
}

var app = builder.Build();

// Forwarded headers must run first so CORS and the per-IP room limiter observe the real client
// behind NPM (docs/ARCHITECTURE.md §7, Slice 6b).
if (knownProxies.Length > 0)
{
    app.UseForwardedHeaders();
}

// The self-host profile publishes the SPA into wwwroot. When it is absent (dev, tests, cloud) no
// static-file or fallback middleware is registered, keeping those pipelines unchanged.
var spaIndexPath = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "index.html");
var serveSpa = File.Exists(spaIndexPath);

if (serveSpa)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.UseCors();
app.UseRateLimiter();

app.MapHealthChecks("/healthz");
app.MapOpenApi();
app.MapSongsEndpoints();
app.MapMediaEndpoints();
app.MapRoomsEndpoints();
app.MapYouTubeEndpoints();
app.MapHub<StageHub>("/hubs/stage");

if (serveSpa)
{
    // Unmatched navigations receive index.html so client routes deep-link; the API surface keeps
    // structured 404s instead of HTML. GET/HEAD only: other verbs on unknown paths get 405.
    app.MapFallback(async (HttpContext context) =>
    {
        if (context.Request.Path.StartsWithSegments("/api")
            || context.Request.Path.StartsWithSegments("/hubs"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(spaIndexPath).ConfigureAwait(false);
    });
}

app.Services.GetRequiredService<MediaLibrary>().LogResolvedRoot();

if (!string.IsNullOrWhiteSpace(connectionString))
{
    await ApplyDatabaseStartupAsync(app).ConfigureAwait(false);
}

app.Run();

static async Task ApplyDatabaseStartupAsync(WebApplication app)
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();

    var pending = (await database.Database.GetPendingMigrationsAsync().ConfigureAwait(false)).ToList();
    StartupLog.ApplyingMigrations(app.Logger, pending.Count);

    await database.Database.MigrateAsync().ConfigureAwait(false);

    var library = app.Services.GetRequiredService<MediaLibrary>();
    await DemoSongSeeder
        .SeedAsync(database, library, app.Logger, CancellationToken.None)
        .ConfigureAwait(false);

    // Cold-start rehydration (Slice 3 review M4): rebuild the live registry from persisted rooms
    // before the host starts serving, so a container restart resumes queues and anchors.
    await app.Services
        .GetRequiredService<RoomRehydrator>()
        .RehydrateAsync(CancellationToken.None)
        .ConfigureAwait(false);
}

/// <summary>Exposed so WebApplicationFactory can boot the real host in integration tests.</summary>
public partial class Program
{
}
