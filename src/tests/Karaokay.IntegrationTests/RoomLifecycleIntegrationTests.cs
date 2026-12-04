extern alias ApiHost;

using System.Net.Http.Json;
using Karaokay.Contracts.Hubs;
using Karaokay.Domain;
using Karaokay.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StageHub = ApiHost::Karaokay.Api.Hubs.StageHub;
using RoomGarbageCollector = ApiHost::Karaokay.Api.Features.RoomGarbageCollector;
using RoomLifecycleOptions = ApiHost::Karaokay.Api.Features.RoomLifecycleOptions;
using RoomRegistry = ApiHost::Karaokay.Api.Features.RoomRegistry;

namespace Karaokay.IntegrationTests;

/// <summary>
/// End-to-end idle-room lifecycle against PostgreSQL (docs/ARCHITECTURE.md §7, Slice 6): a room with
/// no participants is closed by the collector, evicted from the registry, and its code becomes
/// available again through the filtered unique index.
/// </summary>
public sealed class RoomLifecycleIntegrationTests : IClassFixture<PostgresApiFixture>
{
    private readonly PostgresApiFixture _fixture;

    public RoomLifecycleIntegrationTests(PostgresApiFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task CollectorClosesEvictsAndReleasesTheRoomCode()
    {
        Skip.If(_fixture.SkipReason is not null, _fixture.SkipReason ?? "Docker unavailable.");

        using var http = _fixture.Factory.CreateClient();
        var room = await CreateRoomAsync(http).ConfigureAwait(false);

        await using (var connection = await ConnectAsync().ConfigureAwait(false))
        {
            var join = await connection
                .InvokeAsync<JoinAck>("JoinRoom", new JoinRequest(room.Code, "Ada", "guest"))
                .ConfigureAwait(false);
            Assert.True(join.Success);
        }

        var registry = _fixture.Factory.Services.GetRequiredService<RoomRegistry>();
        await WaitForNoParticipantsAsync(registry, room.Code).ConfigureAwait(false);

        var collector = new RoomGarbageCollector(
            registry,
            _fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new RoomLifecycleOptions
            {
                JoinedRoomIdleMinutes = 0,
                NeverJoinedRoomIdleMinutes = 0,
                SweepIntervalSeconds = 60,
            },
            _fixture.Factory.Services.GetRequiredService<IHubContext<StageHub, IStageHubClient>>(),
            NullLogger<RoomGarbageCollector>.Instance,
            TimeProvider.System,
            TimeSpan.FromMinutes(1));

        // The sweep covers the whole registry; other tests sharing this fixture may own idle rooms
        // too. Assert only on the room this test created (backlog nit N-a) instead of a global count.
        await collector.CollectAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.Null(registry.Find(room.Code));

        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
        var closed = await database.Rooms
            .AsNoTracking()
            .SingleAsync(row => row.Code == room.Code)
            .ConfigureAwait(false);
        Assert.NotNull(closed.ClosedAtUtc);

        // The same four-letter code can be persisted for a brand-new open room now that the unique
        // index is filtered to open rows.
        var reused = new PartyRoom
        {
            Id = Guid.NewGuid(),
            Code = room.Code,
            CreatedAtUtc = DateTime.UtcNow,
            Status = Karaokay.Domain.PlaybackStatus.Idle,
        };
        database.Rooms.Add(reused);
        await database.SaveChangesAsync().ConfigureAwait(false);
        Assert.True(await database.Rooms.AnyAsync(row => row.Id == reused.Id).ConfigureAwait(false));

        // And the public create path still works after the sweep.
        await CreateRoomAsync(http).ConfigureAwait(false);
    }

    [SkippableFact]
    public async Task AbsoluteAgeCapClosesARoomWithALiveParticipant()
    {
        Skip.If(_fixture.SkipReason is not null, _fixture.SkipReason ?? "Docker unavailable.");

        using var http = _fixture.Factory.CreateClient();
        var room = await CreateRoomAsync(http).ConfigureAwait(false);

        // Keep the guest connected for the whole sweep: the 12 h cap is the only lifecycle rule that
        // may close a room with live participants (Slice 8).
        await using var connection = await ConnectAsync().ConfigureAwait(false);
        var join = await connection
            .InvokeAsync<JoinAck>("JoinRoom", new JoinRequest(room.Code, "Ada", "guest"))
            .ConfigureAwait(false);
        Assert.True(join.Success);

        var closedReason = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var closedSubscription = connection.On<string>(
            "RoomClosed",
            reason => closedReason.TrySetResult(reason));

        var registry = _fixture.Factory.Services.GetRequiredService<RoomRegistry>();
        var live = registry.Find(room.Code);
        Assert.NotNull(live);
        Assert.Single(live!.Participants);

        var collector = new RoomGarbageCollector(
            registry,
            _fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new RoomLifecycleOptions
            {
                JoinedRoomIdleMinutes = 120,
                NeverJoinedRoomIdleMinutes = 30,
                SweepIntervalSeconds = 60,
                MaxRoomAgeHours = 12,
            },
            _fixture.Factory.Services.GetRequiredService<IHubContext<StageHub, IStageHubClient>>(),
            NullLogger<RoomGarbageCollector>.Instance,
            new FutureTimeProvider(DateTimeOffset.UtcNow.AddHours(13)),
            TimeSpan.FromMinutes(1));

        await collector.CollectAsync(CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(
            RoomGarbageCollector.MaxAgeClosedReason,
            await closedReason.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false));
        Assert.Null(registry.Find(room.Code));

        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();
        var closed = await database.Rooms
            .AsNoTracking()
            .SingleAsync(row => row.Code == room.Code)
            .ConfigureAwait(false);
        Assert.NotNull(closed.ClosedAtUtc);
        Assert.True(closed.ClosedAtUtc > DateTime.UtcNow.AddHours(11));
    }

    private static async Task WaitForNoParticipantsAsync(RoomRegistry registry, string code)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var room = registry.Find(code);
            if (room is not null && room.Participants.Count == 0)
            {
                return;
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        Assert.Fail("Timed out waiting for the hub disconnect to clear the room's participants.");
    }

    private async Task<HubConnection> ConnectAsync()
    {
        using var client = _fixture.Factory.CreateClient();
        var baseAddress = client.BaseAddress ?? new Uri("http://localhost/");

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseAddress, "/hubs/stage"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _fixture.Factory.Server.CreateHandler();
            })
            .Build();

        await connection.StartAsync().ConfigureAwait(false);
        return connection;
    }

    private static async Task<RoomResponse> CreateRoomAsync(HttpClient http)
    {
        using var response = await http.PostAsync("/api/rooms", content: null).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var room = await response.Content.ReadFromJsonAsync<RoomResponse>().ConfigureAwait(false);
        return Assert.IsType<RoomResponse>(room);
    }

    private sealed record RoomResponse(string Code, string RoomId);

    /// <summary>Fixed future clock for the absolute-age sweep, without waiting twelve hours.</summary>
    private sealed class FutureTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
