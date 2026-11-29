extern alias ApiHost;

using System.Collections.Concurrent;
using System.Data;
using System.Net.Http.Json;
using Karaokay.Application;
using Karaokay.Contracts;
using Karaokay.Contracts.Hubs;
using Karaokay.Domain;
using Karaokay.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Identical domain behavior on PostgreSQL and SQL Server (docs/ARCHITECTURE.md §7, Slice 6): the
/// mirrored migration histories apply, demo rows seed with the same GUIDs/titles/durations, the room
/// flow works, both filtered unique indexes exist, and closing a room releases its code.
/// </summary>
public abstract class ProviderMatrixTestsBase
{
    private static readonly (string Slug, string Title, long DurationMs)[] ExpectedDemoSongs =
    [
        ("synth-countdown-canyon", "Countdown Canyon", 39_500),
        ("synth-spoken-telegram", "The Spoken Telegram", 37_500),
        ("synth-twinkle-variations", "Twinkle Variations", 40_400),
    ];

    protected abstract IProviderApiFixture Fixture { get; }

    [SkippableFact]
    public async Task MigrationsApplyAndTheHistoryMatchesAcrossProviders()
    {
        RequireDocker();

        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();

        Assert.Empty(await database.Database.GetPendingMigrationsAsync());
        var applied = (await database.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Contains(applied, id => id.EndsWith("_Initial", StringComparison.Ordinal));
        Assert.Contains(applied, id => id.EndsWith("_AddDownloadJobs", StringComparison.Ordinal));
        Assert.Contains(applied, id => id.EndsWith("_AddRoomQueueSequence", StringComparison.Ordinal));
        Assert.Contains(applied, id => id.EndsWith("_AddRoomLifecycle", StringComparison.Ordinal));
    }

    [SkippableFact]
    public async Task DemoCatalogSeedsIdenticalDeterministicRows()
    {
        RequireDocker();

        using var http = Fixture.Factory.CreateClient();
        var songs = await http
            .GetFromJsonAsync<List<SongSummaryDto>>("/api/songs")
            .ConfigureAwait(false);

        Assert.NotNull(songs);
        Assert.Equal(ExpectedDemoSongs.Length, songs!.Count);

        foreach (var expected in ExpectedDemoSongs)
        {
            var id = DemoSongIds.ForSlug(expected.Slug).ToString();
            var song = Assert.Single(songs, candidate => candidate.Id == id);
            Assert.Equal(expected.Title, song.Title);
            Assert.Equal(expected.DurationMs, song.DurationMs);
            Assert.Equal(id, song.EnqueueId);
        }
    }

    [SkippableFact]
    public async Task RoomFlowCreatesJoinsEnqueuesAndStarts()
    {
        RequireDocker();

        using var http = Fixture.Factory.CreateClient();
        var room = await CreateRoomAsync(http).ConfigureAwait(false);
        var songId = (await GetDemoSongIdsAsync(http, 1).ConfigureAwait(false))[0];

        await using var stage = await ConnectAsync().ConfigureAwait(false);
        await using var guest = await ConnectAsync().ConfigureAwait(false);
        using var stageQueue = new Collector<QueueDelta>(stage, "QueueChanged");
        using var guestQueue = new Collector<QueueDelta>(guest, "QueueChanged");
        using var stagePlayback = new Collector<PlaybackStateDto>(stage, "PlaybackChanged");
        using var guestPlayback = new Collector<PlaybackStateDto>(guest, "PlaybackChanged");

        Assert.True((await JoinAsync(stage, room.Code, "Stage", "stage").ConfigureAwait(false)).Success);
        Assert.True((await JoinAsync(guest, room.Code, "Ada", "guest").ConfigureAwait(false)).Success);

        var ack = await guest
            .InvokeAsync<QueueAck>("EnqueueLibrarySong", songId)
            .ConfigureAwait(false);
        Assert.True(ack.Success);

        await guest.InvokeAsync("StartPlayback").ConfigureAwait(false);

        var playing = await WaitForPlaybackStatusAsync(
                http,
                room.Code,
                Karaokay.Contracts.Hubs.PlaybackStatus.Playing,
                TimeSpan.FromSeconds(20))
            .ConfigureAwait(false);
        Assert.Equal(ack.QueueItemId, playing.Playback.CurrentQueueItemId);

        await WaitForAsync(
                () => stageQueue.Items.Count > 0
                    && guestQueue.Items.Count > 0
                    && stagePlayback.Items.Count > 0
                    && guestPlayback.Items.Count > 0,
                "Timed out waiting for QueueChanged/PlaybackChanged on both clients.")
            .ConfigureAwait(false);
    }

    [SkippableFact]
    public async Task VideoIdFilteredUniqueIndexExistsAndEnforcesDedup()
    {
        RequireDocker();

        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();

        await AssertFilterAsync(database, "Songs", "IX_Songs_VideoId", "VideoId", "IS NOT NULL")
            .ConfigureAwait(false);

        var videoId = "vid" + Guid.NewGuid().ToString("N");
        var first = NewSong(videoId);
        try
        {
            database.Songs.Add(first);
            await database.SaveChangesAsync().ConfigureAwait(false);

            await using var duplicateScope = Fixture.Factory.Services.CreateAsyncScope();
            var duplicateDatabase = duplicateScope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
            duplicateDatabase.Songs.Add(NewSong(videoId));
            var duplicate = await Assert.ThrowsAsync<DbUpdateException>(
                () => duplicateDatabase.SaveChangesAsync()).ConfigureAwait(false);
            Assert.True(duplicate.IsUniqueConstraintViolation());
        }
        finally
        {
            // Mandatory: the SQL Server classes share one collection-scoped database and xUnit does not
            // guarantee test order. The catalog tests assert exactly the three seeded demo songs, so
            // this row must never outlive the test (the filter also removes the duplicate row if the
            // unique index ever regressed and the insert succeeded).
            await using var cleanupScope = Fixture.Factory.Services.CreateAsyncScope();
            var cleanupDatabase = cleanupScope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
            await cleanupDatabase.Songs
                .Where(song => song.VideoId == videoId)
                .ExecuteDeleteAsync()
                .ConfigureAwait(false);
        }
    }

    [SkippableFact]
    public async Task OpenRoomFilteredUniqueIndexAllowsCodeReuseAfterClose()
    {
        RequireDocker();

        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();

        await AssertFilterAsync(database, "Rooms", "IX_Rooms_Code", "ClosedAtUtc", "IS NULL")
            .ConfigureAwait(false);

        var code = NewCode();
        var first = NewRoom(code);
        try
        {
            database.Rooms.Add(first);
            await database.SaveChangesAsync().ConfigureAwait(false);

            await using (var duplicateScope = Fixture.Factory.Services.CreateAsyncScope())
            {
                var duplicateDatabase = duplicateScope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
                duplicateDatabase.Rooms.Add(NewRoom(code));
                var duplicate = await Assert.ThrowsAsync<DbUpdateException>(
                    () => duplicateDatabase.SaveChangesAsync()).ConfigureAwait(false);
                Assert.True(duplicate.IsUniqueConstraintViolation());
            }

            first.ClosedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync().ConfigureAwait(false);

            await using (var reuseScope = Fixture.Factory.Services.CreateAsyncScope())
            {
                var reuseDatabase = reuseScope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
                var reused = NewRoom(code);
                reuseDatabase.Rooms.Add(reused);
                await reuseDatabase.SaveChangesAsync().ConfigureAwait(false);
                Assert.True(await reuseDatabase.Rooms.AnyAsync(row => row.Id == reused.Id));
            }
        }
        finally
        {
            // Mandatory: same collection-scoped database and undefined test order as the song test, so
            // the closed room and its open replacement must not outlive this test either. The random
            // code is the precise identifier the test generated.
            await using var cleanupScope = Fixture.Factory.Services.CreateAsyncScope();
            var cleanupDatabase = cleanupScope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
            await cleanupDatabase.Rooms
                .Where(room => room.Code == code)
                .ExecuteDeleteAsync()
                .ConfigureAwait(false);
        }
    }

    private void RequireDocker() =>
        Skip.If(Fixture.SkipReason is not null, Fixture.SkipReason ?? "Docker unavailable.");

    private async Task AssertFilterAsync(
        KaraokayDbContext database,
        string table,
        string index,
        string column,
        string predicate)
    {
        var isSqlServer = string.Equals(
            Fixture.Provider,
            DatabaseProviders.SqlServer,
            StringComparison.OrdinalIgnoreCase);
        var connection = database.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed)
        {
            await connection.OpenAsync().ConfigureAwait(false);
        }

        try
        {
            await using var command = connection.CreateCommand();
            if (isSqlServer)
            {
                command.CommandText =
                    "SELECT CAST(has_filter AS int), filter_definition FROM sys.indexes "
                    + "WHERE object_id = OBJECT_ID(@table) AND name = @index";
            }
            else
            {
                command.CommandText =
                    "SELECT indexdef FROM pg_indexes "
                    + "WHERE schemaname = 'public' AND tablename = @table AND indexname = @index";
            }

            AddParameter(command, "@table", table);
            AddParameter(command, "@index", index);

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            Assert.True(await reader.ReadAsync().ConfigureAwait(false), $"Index {index} was not found.");

            string definition;
            if (isSqlServer)
            {
                Assert.Equal(1, reader.GetInt32(0));
                definition = reader.GetString(1);
            }
            else
            {
                definition = reader.GetString(0);
            }

            Assert.Contains(column, definition, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(predicate, definition, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (wasClosed)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static void AddParameter(IDbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static Song NewSong(string videoId) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Matrix song " + videoId,
        VideoId = videoId,
        DurationMs = 1_000,
        CreatedAtUtc = DateTime.UtcNow,
    };

    private static PartyRoom NewRoom(string code) => new()
    {
        Id = Guid.NewGuid(),
        Code = code,
        CreatedAtUtc = DateTime.UtcNow,
        Status = Karaokay.Domain.PlaybackStatus.Idle,
    };

    private static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPRSTUVWXYZ";
        var random = Random.Shared;
        return new string(
        [
            alphabet[random.Next(alphabet.Length)],
            alphabet[random.Next(alphabet.Length)],
            alphabet[random.Next(alphabet.Length)],
            alphabet[random.Next(alphabet.Length)],
        ]);
    }

    private async Task<HubConnection> ConnectAsync()
    {
        using var client = Fixture.Factory.CreateClient();
        var baseAddress = client.BaseAddress ?? new Uri("http://localhost/");

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseAddress, "/hubs/stage"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => Fixture.Factory.Server.CreateHandler();
            })
            .Build();

        await connection.StartAsync().ConfigureAwait(false);
        return connection;
    }

    private static async Task<JoinAck> JoinAsync(
        HubConnection connection,
        string roomCode,
        string displayName,
        string role) =>
        await connection
            .InvokeAsync<JoinAck>("JoinRoom", new JoinRequest(roomCode, displayName, role))
            .ConfigureAwait(false);

    private static async Task<RoomResponse> CreateRoomAsync(HttpClient http)
    {
        using var response = await http.PostAsync("/api/rooms", content: null).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var room = await response.Content.ReadFromJsonAsync<RoomResponse>().ConfigureAwait(false);
        return Assert.IsType<RoomResponse>(room);
    }

    private static async Task<IReadOnlyList<Guid>> GetDemoSongIdsAsync(HttpClient http, int count)
    {
        var songs = await http
            .GetFromJsonAsync<List<SongSummaryDto>>("/api/songs")
            .ConfigureAwait(false);

        Assert.NotNull(songs);
        var ids = songs!
            .Select(song => song.EnqueueId)
            .Where(id => id is not null && Guid.TryParse(id, out _))
            .Select(id => Guid.Parse(id!))
            .Distinct()
            .Take(count)
            .ToArray();

        Assert.Equal(count, ids.Length);
        return ids;
    }

    private static async Task<RoomSnapshot> WaitForPlaybackStatusAsync(
        HttpClient http,
        string roomCode,
        Karaokay.Contracts.Hubs.PlaybackStatus status,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var snapshot = await http
                .GetFromJsonAsync<RoomSnapshot>($"/api/rooms/{roomCode}")
                .ConfigureAwait(false);
            if (snapshot is not null && snapshot.Playback.Status == status)
            {
                return snapshot;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        Assert.Fail($"Timed out waiting for playback status {status}.");
        return null!;
    }

    private static async Task WaitForAsync(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        Assert.Fail(message);
    }

    private sealed record RoomResponse(string Code, string RoomId);

    private sealed class Collector<T> : IDisposable
    {
        private readonly ConcurrentQueue<T> _items = new();
        private readonly IDisposable _subscription;

        public Collector(HubConnection connection, string method)
        {
            _subscription = connection.On<T>(method, item => _items.Enqueue(item));
        }

        public IReadOnlyList<T> Items => [.. _items];

        public void Dispose() => _subscription.Dispose();
    }
}
