extern alias ApiHost;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Karaokay.Application;
using Karaokay.Contracts;
using Karaokay.Contracts.Hubs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace Karaokay.IntegrationTests;

/// <summary>
/// The public cloud profile (docs/ARCHITECTURE.md §7, Slice 6): SQL Server persistence, the demo
/// catalog still seeds so rooms/queues work, but media bytes and YouTube ingestion are unavailable.
/// Booted with the real <c>cloud</c> environment against the SQL Server container.
/// </summary>
[Collection(SqlServerSharedFixture.Name)]
public sealed class CloudIsolationIntegrationTests
{
    private static readonly (string Slug, string Title, long DurationMs)[] ExpectedDemoSongs =
    [
        ("synth-countdown-canyon", "Countdown Canyon", 39_500),
        ("synth-spoken-telegram", "The Spoken Telegram", 37_500),
        ("synth-twinkle-variations", "Twinkle Variations", 40_400),
    ];

    private readonly SqlServerApiFixture _fixture;

    public CloudIsolationIntegrationTests(SqlServerApiFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task CatalogStillListsTheThreeSeededDemoSongs()
    {
        RequireDocker();

        using var http = _fixture.CloudFactory.CreateClient();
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
        }
    }

    [SkippableFact]
    public async Task MediaEndpointsReturn404ProblemDetails()
    {
        RequireDocker();

        using var http = _fixture.CloudFactory.CreateClient();
        var songId = DemoSongIds.ForSlug("synth-twinkle-variations");

        foreach (var stem in new[] { "instrumental", "vocals", "lyrics", "video" })
        {
            using var response = await http
                .GetAsync($"/api/songs/{songId}/{stem}")
                .ConfigureAwait(false);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.Contains("Media endpoints disabled", body);
            Assert.Contains("Media endpoints disabled on this deployment.", body);
        }
    }

    [SkippableFact]
    public async Task YouTubeRestAndHubSurfaceReportDisabled()
    {
        RequireDocker();

        using var http = _fixture.CloudFactory.CreateClient();
        using var search = await http
            .GetAsync("/api/youtube/search?query=karaoke")
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Forbidden, search.StatusCode);

        using var enqueue = await http.PostAsJsonAsync(
            "/api/youtube/enqueue",
            new YouTubeEnqueueRequest(
                "dQw4w9WgXcQ",
                "Ada",
                "dQw4w9WgXcQ",
                "Disabled",
                "Karaokay CI",
                60)).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Forbidden, enqueue.StatusCode);

        var room = await CreateRoomAsync(http).ConfigureAwait(false);
        await using var connection = await ConnectAsync().ConfigureAwait(false);
        var errors = new ConcurrentQueue<HubErrorDto>();
        using var subscription = connection.On<HubErrorDto>("HubError", errors.Enqueue);

        var join = await connection
            .InvokeAsync<JoinAck>("JoinRoom", new JoinRequest(room.Code, "Ada", "guest"))
            .ConfigureAwait(false);
        Assert.True(join.Success);

        var results = await connection
            .InvokeAsync<IReadOnlyList<YouTubeSearchResultDto>>("SearchYouTube", "karaoke")
            .ConfigureAwait(false);
        Assert.Empty(results);

        var ack = await connection
            .InvokeAsync<QueueAck>(
                "EnqueueYouTubeSong",
                new YouTubeQueueRequest("dQw4w9WgXcQ", "Disabled", "Karaokay CI", 60))
            .ConfigureAwait(false);
        Assert.False(ack.Success);
        Assert.Equal(HubErrorCodes.YouTubeDisabled, ack.Reason);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline
            && !errors.Any(error => error.Code == HubErrorCodes.YouTubeDisabled))
        {
            await Task.Delay(25).ConfigureAwait(false);
        }

        Assert.Contains(errors, error => error.Code == HubErrorCodes.YouTubeDisabled);
    }

    [SkippableFact]
    public async Task RoomFlowWorksEndToEndOnSqlServer()
    {
        RequireDocker();

        using var http = _fixture.CloudFactory.CreateClient();
        var room = await CreateRoomAsync(http).ConfigureAwait(false);
        var songId = await GetFirstDemoSongIdAsync(http).ConfigureAwait(false);

        await using var guest = await ConnectAsync().ConfigureAwait(false);
        var join = await guest
            .InvokeAsync<JoinAck>("JoinRoom", new JoinRequest(room.Code, "Ada", "guest"))
            .ConfigureAwait(false);
        Assert.True(join.Success);

        var ack = await guest
            .InvokeAsync<QueueAck>("EnqueueLibrarySong", songId)
            .ConfigureAwait(false);
        Assert.True(ack.Success);

        await guest.InvokeAsync("StartPlayback").ConfigureAwait(false);

        var deadline = DateTime.UtcNow.AddSeconds(20);
        RoomSnapshot? snapshot = null;
        while (DateTime.UtcNow < deadline)
        {
            snapshot = await http
                .GetFromJsonAsync<RoomSnapshot>($"/api/rooms/{room.Code}")
                .ConfigureAwait(false);
            if (snapshot?.Playback.Status == Karaokay.Contracts.Hubs.PlaybackStatus.Playing)
            {
                break;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        Assert.NotNull(snapshot);
        Assert.Equal(Karaokay.Contracts.Hubs.PlaybackStatus.Playing, snapshot!.Playback.Status);
        Assert.Equal(ack.QueueItemId, snapshot.Playback.CurrentQueueItemId);
    }

    private void RequireDocker() =>
        Skip.If(_fixture.SkipReason is not null, _fixture.SkipReason ?? "Docker unavailable.");

    private async Task<HubConnection> ConnectAsync()
    {
        using var client = _fixture.CloudFactory.CreateClient();
        var baseAddress = client.BaseAddress ?? new Uri("http://localhost/");

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseAddress, "/hubs/stage"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _fixture.CloudFactory.Server.CreateHandler();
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

    private static async Task<Guid> GetFirstDemoSongIdAsync(HttpClient http)
    {
        var songs = await http
            .GetFromJsonAsync<List<SongSummaryDto>>("/api/songs")
            .ConfigureAwait(false);
        Assert.NotNull(songs);
        var enqueueId = songs!
            .Select(song => song.EnqueueId)
            .First(id => id is not null && Guid.TryParse(id, out _));
        return Guid.Parse(enqueueId!);
    }

    private sealed record RoomResponse(string Code, string RoomId);
}
