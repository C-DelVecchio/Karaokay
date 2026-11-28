using System.Security.Claims;
using Karaokay.Api.Features;
using Karaokay.Api.Hubs;
using Karaokay.Contracts.Hubs;
using Karaokay.Infrastructure.MediaIngest;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Karaokay.UnitTests;

/// <summary>
/// Hub-level coverage for the one-stage-per-room claim (docs/ARCHITECTURE.md §7, Slice 6). A second
/// live stage is denied with <see cref="HubErrorCodes.StageAlreadyClaimed"/>, is not registered as a
/// room member, receives no snapshot, and later commands fail with <c>NotJoined</c>; disconnecting
/// the owner frees the claim.
/// </summary>
public sealed class StageHubJoinTests
{
    [Fact]
    public async Task SecondStageIsDeniedAndDoesNotBecomeAMember()
    {
        var context = CreateContext();
        var first = context.CreateHub("stage-1");
        var second = context.CreateHub("stage-2");

        var firstAck = await first.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"));
        Assert.True(firstAck.Success);
        Assert.NotNull(context.Registry.FindMembership("stage-1"));
        var snapshotsBeforeDenial = context.HubClient.Snapshots.Count;

        var secondAck = await second.JoinRoom(new JoinRequest(context.Room.Code, "Intruder", "stage"));

        Assert.False(secondAck.Success);
        Assert.Null(secondAck.SessionToken);
        Assert.Equal(HubErrorCodes.StageAlreadyClaimed, secondAck.Reason);
        Assert.Null(context.Registry.FindMembership("stage-2"));
        Assert.Contains(
            context.HubClient.HubErrors,
            error => error.Code == HubErrorCodes.StageAlreadyClaimed);

        // The denial contract sends no room state: the denied connection is not a member.
        Assert.Equal(snapshotsBeforeDenial, context.HubClient.Snapshots.Count);
        Assert.Equal("stage-1", context.Room.StageConnectionId);
        Assert.Single(context.Room.Participants);

        await Assert.ThrowsAsync<HubException>(() => second.Ping(new PingPayload(1)));
        Assert.Contains(context.HubClient.HubErrors, error => error.Code == HubErrorCodes.NotJoined);
    }

    [Fact]
    public async Task DeniedStageJoinDetachesAFormerGuestFromTheGroup()
    {
        var context = CreateContext();
        Assert.True((await context
            .CreateHub("stage-1")
            .JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"))).Success);

        var guest = context.CreateHub("guest-1");
        Assert.True((await guest
            .JoinRoom(new JoinRequest(context.Room.Code, "Ada", "guest"))).Success);
        Assert.Contains(
            context.Groups.Added,
            entry => entry.ConnectionId == "guest-1" && entry.GroupName == context.Room.Code);

        var denied = await guest.JoinRoom(new JoinRequest(context.Room.Code, "Ada", "stage"));
        Assert.False(denied.Success);
        Assert.Equal(HubErrorCodes.StageAlreadyClaimed, denied.Reason);

        // The former guest is removed from the SignalR group, so it stops receiving broadcasts
        // even though its join was denied.
        Assert.Contains(
            context.Groups.Removed,
            entry => entry.ConnectionId == "guest-1" && entry.GroupName == context.Room.Code);
        Assert.Null(context.Registry.FindMembership("guest-1"));
        Assert.Equal("stage-1", context.Room.StageConnectionId);
    }

    [Fact]
    public void UpsertParticipantCannotStealTheStageClaim()
    {
        var context = CreateContext();
        Assert.True(context.Room.TryRegisterStage(StageParticipant("stage-1")));

        Assert.Throws<InvalidOperationException>(
            () => context.Room.UpsertParticipant(StageParticipant("stage-2")));
        Assert.Equal("stage-1", context.Room.StageConnectionId);
        Assert.Single(context.Room.Participants);
    }

    [Fact]
    public async Task DenialLeavesRoomStateUntouchedAndGuestsStillJoin()
    {
        var context = CreateContext();
        var owner = context.CreateHub("stage-1");
        var intruder = context.CreateHub("stage-2");
        var guest = context.CreateHub("guest-1");

        Assert.True((await owner.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"))).Success);
        var before = QueueService.BuildSnapshot(context.Room);

        Assert.False((await intruder.JoinRoom(new JoinRequest(context.Room.Code, "Intruder", "stage"))).Success);
        var after = QueueService.BuildSnapshot(context.Room);

        Assert.Equal(before.RoomCode, after.RoomCode);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.QueueSequence, after.QueueSequence);
        Assert.Equal(before.GuestCount, after.GuestCount);
        Assert.Empty(after.Queue);
        Assert.Equal("stage-1", context.Room.StageConnectionId);

        var guestAck = await guest.JoinRoom(new JoinRequest(context.Room.Code, "Ada", "guest"));
        Assert.True(guestAck.Success);
        Assert.NotNull(guestAck.SessionToken);
        Assert.NotNull(context.Registry.FindMembership("guest-1"));
        Assert.Equal(1, context.Room.GuestCount);
    }

    [Fact]
    public async Task DisconnectFreesTheStageClaimForANewStage()
    {
        var context = CreateContext();
        var first = context.CreateHub("stage-1");
        var second = context.CreateHub("stage-2");

        Assert.True((await first.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"))).Success);
        Assert.False((await second.JoinRoom(new JoinRequest(context.Room.Code, "Blocked", "stage"))).Success);

        await first.OnDisconnectedAsync(exception: null);

        Assert.Null(context.Registry.FindMembership("stage-1"));
        Assert.Null(context.Room.StageConnectionId);

        var retry = await second.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"));
        Assert.True(retry.Success);
        Assert.Equal("stage-2", context.Room.StageConnectionId);
        Assert.NotNull(context.Registry.FindMembership("stage-2"));
    }

    [Fact]
    public async Task RejoinByTheSameStageConnectionIsIdempotent()
    {
        var context = CreateContext();
        var stage = context.CreateHub("stage-1");

        Assert.True((await stage.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"))).Success);
        var rejoin = await stage.JoinRoom(new JoinRequest(context.Room.Code, "Stage", "stage"));

        Assert.True(rejoin.Success);
        Assert.Equal("stage-1", context.Room.StageConnectionId);
        Assert.Single(context.Room.Participants);
    }

    [Fact]
    public async Task SameIdentityGuestRejoinEmitsNoParticipantLeftAndKeepsTheGroup()
    {
        var context = CreateContext();
        var guest = context.CreateHub("guest-1");
        Assert.True((await guest
            .JoinRoom(new JoinRequest(context.Room.Code, "Ada", "guest"))).Success);

        // Same role + display name: the hub must treat this as a rejoin, not a leave/replace.
        var rejoin = await guest.JoinRoom(new JoinRequest(context.Room.Code, "Ada", "guest"));

        Assert.True(rejoin.Success);
        Assert.DoesNotContain("ParticipantLeft", context.HubClient.Events);
        Assert.DoesNotContain(
            context.Groups.Removed,
            entry => entry.ConnectionId == "guest-1" && entry.GroupName == context.Room.Code);
        Assert.Equal(1, context.Room.GuestCount);
        Assert.NotNull(context.Registry.FindMembership("guest-1"));
    }

    private static HubTestContext CreateContext()
    {
        var registry = new RoomRegistry();
        var room = RoomTestHarness.CreateRoom();
        Assert.True(registry.TryAdd(room));

        return new HubTestContext(registry, room);
    }

    private static RoomParticipant StageParticipant(string connectionId) =>
        new(
            connectionId,
            "Stage",
            RoomRoles.Stage,
            Guid.NewGuid().ToString("N"),
            Guid.NewGuid());

    private sealed class HubTestContext
    {
        public HubTestContext(RoomRegistry registry, RoomState room)
        {
            Registry = registry;
            Room = room;
            Groups = new RecordingGroupManager();
            var (queue, hubClient, hubContext) = RoomTestHarness.CreateQueueService();
            Queue = queue;
            HubClient = hubClient;
            HubContext = hubContext;
            Rooms = new RoomService(
                registry,
                new NoDatabaseScopeFactory(),
                NullLogger<RoomService>.Instance);
            Authority = new PlaybackAuthority(
                registry,
                queue,
                hubContext,
                NullLogger<PlaybackAuthority>.Instance);
            YouTube = new YouTubeIngestionService(
                null!,
                null!,
                null!,
                null!,
                registry,
                queue,
                null!,
                hubContext,
                Options.Create(new FeatureOptions()),
                Options.Create(new YtDlpOptions()),
                NullLogger<YouTubeIngestionService>.Instance);
        }

        public RoomRegistry Registry { get; }

        public RoomState Room { get; }

        public RecordingGroupManager Groups { get; }

        public QueueService Queue { get; }

        public RecordingHubClient HubClient { get; }

        public FakeHubContext HubContext { get; }

        public RoomService Rooms { get; }

        public PlaybackAuthority Authority { get; }

        public YouTubeIngestionService YouTube { get; }

        public StageHub CreateHub(string connectionId)
        {
            var hub = new StageHub(
                Registry,
                Rooms,
                Queue,
                Authority,
                YouTube,
                Options.Create(new FeatureOptions()),
                NullLogger<StageHub>.Instance)
            {
                Context = new TestHubCallerContext(connectionId),
                Clients = new TestHubCallerClients(HubClient),
                Groups = Groups,
            };

            return hub;
        }
    }

    private sealed class TestHubCallerContext(string connectionId) : HubCallerContext
    {
        public override string ConnectionId { get; } = connectionId;

        public override string? UserIdentifier => null;

        public override ClaimsPrincipal? User => null;

        public override IDictionary<object, object?> Items { get; } =
            new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
            // No transport in these tests.
        }
    }

    private sealed class TestHubCallerClients(RecordingHubClient client)
        : IHubCallerClients<IStageHubClient>
    {
        public IStageHubClient All => client;

        public IStageHubClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => client;

        public IStageHubClient Caller => client;

        public IStageHubClient Client(string connectionId) => client;

        public IStageHubClient Clients(IReadOnlyList<string> connectionIds) => client;

        public IStageHubClient Group(string groupName) => client;

        public IStageHubClient GroupExcept(
            string groupName,
            IReadOnlyList<string> excludedConnectionIds) => client;

        public IStageHubClient Groups(IReadOnlyList<string> groupNames) => client;

        public IStageHubClient Others => client;

        public IStageHubClient OthersInGroup(string groupName) => client;

        public IStageHubClient User(string userId) => client;

        public IStageHubClient Users(IReadOnlyList<string> userIds) => client;
    }

    private sealed class RecordingGroupManager : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = [];

        public List<(string ConnectionId, string GroupName)> Removed { get; } = [];

        public Task AddToGroupAsync(
            string connectionId,
            string groupName,
            CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(
            string connectionId,
            string groupName,
            CancellationToken cancellationToken = default)
        {
            Removed.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
    }
}
