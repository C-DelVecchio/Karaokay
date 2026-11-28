using Karaokay.Api.Features;
using Karaokay.Contracts.Hubs;
using Karaokay.Domain;
using Karaokay.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Karaokay.UnitTests;

/// <summary>
/// Deterministic coverage for the idle-room lifecycle sweep (docs/ARCHITECTURE.md §7, Slice 6):
/// never-joined rooms use the shorter budget, joined rooms the longer one, live participants always
/// win, and a close persists <c>ClosedAtUtc</c> before the registry evicts the room.
/// </summary>
public sealed class RoomGarbageCollectorTests
{
    private static readonly RoomLifecycleOptions Defaults = new()
    {
        JoinedRoomIdleMinutes = 120,
        NeverJoinedRoomIdleMinutes = 30,
        SweepIntervalSeconds = 60,
    };

    [Fact]
    public async Task NeverJoinedRoomClosesAfterTheShorterBudget()
    {
        var start = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var registry = new RoomRegistry();
        var room = RoomTestHarness.CreateRoom("ABCD");
        Assert.True(registry.TryAdd(room));
        room.Touch(start.UtcDateTime);
        var collector = CreateCollector(registry, clock, Defaults);

        clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(0, await collector.CollectAsync(CancellationToken.None));
        Assert.NotNull(registry.Find(room.Code));

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await collector.CollectAsync(CancellationToken.None));
        Assert.Null(registry.Find(room.Code));
    }

    [Fact]
    public async Task JoinedRoomUsesTheLongerBudget()
    {
        var start = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var registry = new RoomRegistry();
        var room = RoomTestHarness.CreateRoom("ABCD");
        Assert.True(registry.TryAdd(room));
        room.NoteParticipantJoined(start.UtcDateTime);
        room.UpsertParticipant(Participant("guest-1", RoomRoles.Guest));
        Assert.NotNull(room.RemoveParticipant("guest-1"));

        var collector = CreateCollector(registry, clock, Defaults);

        clock.Advance(TimeSpan.FromMinutes(119));
        Assert.Equal(0, await collector.CollectAsync(CancellationToken.None));
        Assert.NotNull(registry.Find(room.Code));

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await collector.CollectAsync(CancellationToken.None));
        Assert.Null(registry.Find(room.Code));
    }

    [Fact]
    public async Task LiveParticipantAlwaysPreventsClosure()
    {
        var start = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var registry = new RoomRegistry();
        var room = RoomTestHarness.CreateRoom("ABCD");
        Assert.True(registry.TryAdd(room));
        room.NoteParticipantJoined(start.UtcDateTime);
        room.UpsertParticipant(Participant("guest-1", RoomRoles.Guest));

        var collector = CreateCollector(registry, clock, Defaults);
        clock.Advance(TimeSpan.FromHours(10));

        Assert.Equal(0, await collector.CollectAsync(CancellationToken.None));
        Assert.NotNull(registry.Find(room.Code));
        Assert.Single(room.Participants);
    }

    [Fact]
    public async Task ClosePersistsClosedAtUtcBeforeEvictingTheRegistry()
    {
        var start = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var registry = new RoomRegistry();
        var room = RoomTestHarness.CreateRoom("ABCD");
        Assert.True(registry.TryAdd(room));
        room.NoteParticipantJoined(start.UtcDateTime);

        var options = new DbContextOptionsBuilder<KaraokayDbContext>()
            .UseInMemoryDatabase($"room-gc-{Guid.NewGuid():N}")
            .Options;
        await using var database = new KaraokayDbContext(options);
        database.Rooms.Add(new PartyRoom
        {
            Id = room.Id,
            Code = room.Code,
            CreatedAtUtc = room.CreatedAtUtc,
            Status = Karaokay.Domain.PlaybackStatus.Idle,
        });
        await database.SaveChangesAsync();

        var collector = CreateCollector(
            registry,
            clock,
            Defaults,
            new FixedDatabaseScopeFactory(database));

        clock.Advance(TimeSpan.FromMinutes(121));
        Assert.Equal(1, await collector.CollectAsync(CancellationToken.None));

        Assert.Null(registry.Find(room.Code));
        var persisted = await database.Rooms.AsNoTracking().SingleAsync(row => row.Id == room.Id);
        Assert.NotNull(persisted.ClosedAtUtc);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, persisted.ClosedAtUtc);

        // A second sweep is a no-op: the registry no longer owns the room.
        Assert.Equal(0, await collector.CollectAsync(CancellationToken.None));
    }

    private static RoomGarbageCollector CreateCollector(
        RoomRegistry registry,
        TimeProvider clock,
        RoomLifecycleOptions options,
        IServiceScopeFactory? scopeFactory = null) =>
        new(
            registry,
            scopeFactory ?? new NoDatabaseScopeFactory(),
            options,
            NullLogger<RoomGarbageCollector>.Instance,
            clock,
            TimeSpan.FromMinutes(1));

    private static RoomParticipant Participant(string connectionId, string role) =>
        new(
            connectionId,
            "Tester",
            role,
            Guid.NewGuid().ToString("N"),
            Guid.NewGuid());
}
