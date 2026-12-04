using System.Globalization;

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;

using Karaokay.Contracts.Hubs;
using Karaokay.Stage.Audio;
using Karaokay.Stage.Core.Lyrics;
using Karaokay.Stage.Core.Room;
using Karaokay.Stage.Core.Settings;
using Karaokay.Stage.Core.Sync;
using Karaokay.Stage.Core.Video;
using Karaokay.Stage.Stage;

using OperationCanceledException = System.OperationCanceledException;
using Path = System.IO.Path;

namespace Karaokay.Stage;

#pragma warning disable CA1812 // Instantiated by the Android runtime.
#pragma warning disable CA1031 // UI boundary: report network/media failures instead of crashing the stage.
#pragma warning disable CA2000 // Views are owned by the content hierarchy and disposed with the Activity.

/// <summary>
/// The Android TV stage (Slice 8): joins the room as the stage, loads the current song's media,
/// drives the Oboe engine, renders Skia lyrics from the engine clock, switches to ExoPlayer video
/// for YouTube songs, and keeps the room QR visible as a corner overlay.
/// </summary>
[Activity(
    Name = "com.karaokay.stage.StageActivity",
    Exported = false,
    ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
        ConfigChanges.KeyboardHidden | ConfigChanges.UiMode)]
internal sealed class StageActivity : Activity
{
    internal const string ExtraRoomCode = "roomCode";

    private const string Tag = "KaraokayStage";
    private const int MicPermissionRequest = 1001;
    private const int RenderIntervalMs = 33;

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Handler _handler = new(Looper.MainLooper!);
    private readonly Java.Lang.Runnable _renderRunnable;
    private readonly VideoPacingController _videoPacing = new();

    private StageSettings _settings = StageSettings.Default;
    private RoomConnectionService? _room;
    private KaraokeRenderer? _renderer;
    private VideoSurfaceView? _video;
    private DriftStatsOverlay? _drift;
    private FrameLayout? _cornerQr;
    private ImageView? _cornerQrImage;
    private TextView? _notice;
    private TextView? _countIn;
    private ProgressBar? _guideBar;
    private Bitmap? _qrBitmap;
    private string? _roomCode;

    private Guid? _loadedQueueItemId;
    private SongDto? _currentSong;
    private string? _instrumentalPath;
    private string? _guidePath;
    private bool _videoMode;
    private bool _engineRunning;
    private bool _playerPaused;
    private bool _calibrated;
    private double _calibrationOffsetMs;
    private double _loadTargetMs;
    private bool _hardSeekUsed;
    private double _appliedVideoRate = 1.0;
    private int _guideVolumePercent = 60;
    private int _loadGeneration;
    private bool _forceReload;
    private bool _disposed;

    internal StageActivity()
    {
        _renderRunnable = new Java.Lang.Runnable(RenderTick);
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        _settings = StageSettingsLoader.Load(this);
        _roomCode = Intent?.GetStringExtra(ExtraRoomCode);
        if (string.IsNullOrWhiteSpace(_roomCode))
        {
            Toast.MakeText(this, "No room code supplied.", ToastLength.Long)?.Show();
            Finish();
            return;
        }

        BuildUi();
        EnsureMicrophonePermission(this);
        ConnectRoom();
        _ = LoadCornerQrAsync(_roomCode);
        _handler.Post(_renderRunnable);
    }

    protected override void OnResume()
    {
        base.OnResume();
        EnsureEngineStarted();
        if (_currentSong is not null && _room?.State.Playback is PlaybackStateDto playback)
        {
            _forceReload = true;
            _ = ApplyPlaybackAsync(playback);
        }

        _handler.Post(_renderRunnable);
    }

    protected override void OnPause()
    {
        _handler.RemoveCallbacks(_renderRunnable);
        _video?.Pause();
        _drift?.StopPolling();
        AudioEngine.Stop();
        _engineRunning = false;
        _playerPaused = true;
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _disposed = true;
        _handler.RemoveCallbacks(_renderRunnable);
        _cts.Cancel();
        _cts.Dispose();
        _ = DisposeRoomAsync();
        _http.Dispose();
        _loadGate.Dispose();
        _renderRunnable.Dispose();
        _handler.Dispose();
        _renderer?.Dispose();
        _video?.Dispose();
        _drift?.Dispose();
        _qrBitmap?.Recycle();
        _qrBitmap = null;
        base.OnDestroy();
    }

    private async Task DisposeRoomAsync()
    {
        if (_room is not null)
        {
            await _room.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        switch (keyCode)
        {
            case Keycode.Menu:
                _drift?.ToggleVisibility();
                return true;
            case Keycode.Info:
            case Keycode.Q:
                ToggleCornerQr();
                return true;
            case Keycode.DpadCenter:
            case Keycode.Enter:
            case Keycode.MediaPlayPause:
                TogglePlayPause();
                return true;
            case Keycode.MediaNext:
            case Keycode.DpadRight:
                _ = _room?.SkipSongAsync();
                return true;
            case Keycode.MediaPrevious:
            case Keycode.DpadLeft:
                _ = _room?.RestartSongAsync();
                return true;
            case Keycode.DpadUp:
                ChangeGuideVolume(5);
                return true;
            case Keycode.DpadDown:
                ChangeGuideVolume(-5);
                return true;
            default:
                return base.OnKeyDown(keyCode, e);
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
        Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != MicPermissionRequest)
        {
            return;
        }

        Android.Util.Log.Info(Tag, "RECORD_AUDIO permission result received; restarting engine.");
        AudioEngine.Stop();
        _engineRunning = false;
        EnsureEngineStarted();
    }

    private void BuildUi()
    {
        var root = new FrameLayout(this);
        root.SetBackgroundColor(Color.Black);

        _renderer = new KaraokeRenderer(this);
        root.AddView(_renderer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _video = new VideoSurfaceView(this)
        {
            Visibility = ViewStates.Gone,
        };
        _video.PlaybackEnded += OnVideoEnded;
        _video.Error += message => RunOnUiThread(() => ShowNotice($"Video unavailable — {message}"));
        root.AddView(_video, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _drift = new DriftStatsOverlay(this)
        {
            Visibility = ViewStates.Gone,
        };
        root.AddView(_drift, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _countIn = new TextView(this)
        {
            Text = string.Empty,
            Visibility = ViewStates.Gone,
        };
        _countIn.SetTextColor(Color.White);
        _countIn.SetTextSize(Android.Util.ComplexUnitType.Sp, 120.0f);
        _countIn.Gravity = GravityFlags.Center;
        root.AddView(_countIn, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _notice = new TextView(this)
        {
            Text = string.Empty,
            Visibility = ViewStates.Gone,
        };
        _notice.SetTextColor(Color.White);
        _notice.SetTextSize(Android.Util.ComplexUnitType.Sp, 18.0f);
        _notice.SetBackgroundColor(Color.Argb(220, 24, 24, 24));
        _notice.SetPadding(Dp(24), Dp(12), Dp(24), Dp(12));
        var noticeParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal,
            BottomMargin = Dp(32),
        };
        root.AddView(_notice, noticeParams);

        _guideBar = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 100,
            Progress = _guideVolumePercent,
        };
        var guideParams = new FrameLayout.LayoutParams(Dp(240), Dp(16))
        {
            Gravity = GravityFlags.Bottom | GravityFlags.Start,
            LeftMargin = Dp(24),
            BottomMargin = Dp(24),
        };
        root.AddView(_guideBar, guideParams);

        _cornerQr = BuildCornerQr();
        var cornerParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Top | GravityFlags.End,
            TopMargin = Dp(20),
            RightMargin = Dp(20),
        };
        root.AddView(_cornerQr, cornerParams);

        SetContentView(root);
        ApplyGuideVolume(_guideVolumePercent / 100.0);
    }

    private FrameLayout BuildCornerQr()
    {
        var panel = new FrameLayout(this);
        panel.SetBackgroundColor(Color.Argb(200, 8, 12, 16));
        panel.SetPadding(Dp(12), Dp(8), Dp(12), Dp(12));

        var column = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
        };
        column.SetGravity(GravityFlags.CenterHorizontal);

        var cornerCode = new TextView(this)
        {
            Text = _roomCode,
        };
        cornerCode.SetTextColor(Color.White);
        cornerCode.SetTextSize(Android.Util.ComplexUnitType.Sp, 28.0f);
        cornerCode.Gravity = GravityFlags.Center;
        column.AddView(cornerCode);

        _cornerQrImage = new ImageView(this);
        _cornerQrImage.SetScaleType(ImageView.ScaleType.FitCenter);
        _cornerQrImage.SetBackgroundColor(Color.White);
        column.AddView(_cornerQrImage, new LinearLayout.LayoutParams(Dp(148), Dp(148)));

        panel.AddView(column);
        return panel;
    }

    private void ConnectRoom()
    {
        _room = new RoomConnectionService(_settings);
        _room.StatusChanged += status => RunOnUiThread(() => OnStatusChanged(status));
        _room.SnapshotChanged += _ => _forceReload = true;
        _room.PlaybackChanged += playback => RunOnUiThread(() => _ = ApplyPlaybackAsync(playback));
        _room.CountdownTicked += tick => RunOnUiThread(() => ApplyCountdownTick(tick));
        _room.HubError += error => RunOnUiThread(() => ShowNotice(error.Message));
        _room.RoomClosed += reason => RunOnUiThread(() => ShowNotice($"Room closed: {reason}"));
        _room.StageClaimChanged += state => RunOnUiThread(() => OnClaimChanged(state));
        _room.GuestCountChanged += count => RunOnUiThread(() => Android.Util.Log.Info(
            Tag,
            FormattableString.Invariant($"guests={count}")));

        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        if (_room is null || _roomCode is null)
        {
            return;
        }

        try
        {
            JoinAck ack = await _room.JoinAsync(_roomCode, _cts.Token).ConfigureAwait(false);
            if (!ack.Success)
            {
                string message = StageClaimPolicy.Classify(ack) == StageJoinOutcome.AlreadyClaimed
                    ? StageClaimPolicy.DeniedMessage
                    : $"Join failed: {ack.Reason}";
                ShowNotice(message);
                return;
            }

            await _room.UpdateStageCapabilitiesAsync(20, _cts.Token).ConfigureAwait(false);
            RunOnUiThread(ClearNotice);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn(Tag, ex.Message);
            ShowNotice("Could not connect to the room. Check settings.json and the server.");
        }
    }

    private void OnStatusChanged(StageConnectionStatus status)
    {
        if (status == StageConnectionStatus.Reconnecting)
        {
            ShowNotice("Reconnecting to the room...");
        }
        else if (status == StageConnectionStatus.Disconnected)
        {
            ShowNotice("Disconnected from the room. Reconnecting...");
        }
        else if (status == StageConnectionStatus.Connected)
        {
            ClearNotice();
        }
    }

    private void OnClaimChanged(StageClaimState state)
    {
        if (state.Denied)
        {
            ShowNotice(state.Retrying
                ? "Another stage is connected. Retrying..."
                : StageClaimPolicy.DeniedMessage);
        }
        else
        {
            ClearNotice();
        }
    }

    private async Task ApplyPlaybackAsync(PlaybackStateDto playback)
    {
        if (_disposed)
        {
            return;
        }

        if (playback.CurrentSong is null || playback.CurrentQueueItemId is not Guid queueItemId)
        {
            StopMedia();
            return;
        }

        if (playback.Status == PlaybackStatus.Countdown)
        {
            if (_loadedQueueItemId is not null)
            {
                StopMedia();
            }

            int totalBeats = _room?.State.Countdown?.TotalBeats ?? 4;
            _renderer?.SetRoomCountIn(playback.CountdownRemainingBeats ?? totalBeats, totalBeats);
            return;
        }

        if (playback.Status is PlaybackStatus.Idle or PlaybackStatus.AwaitingDownload
            or PlaybackStatus.SongEnded)
        {
            StopMedia();
            return;
        }

        bool video = VideoPacing.IsYouTubePlayback(playback);
        bool itemChanged = _loadedQueueItemId != queueItemId || _forceReload;
        double targetMs = VideoPacing.ExpectedPositionMs(playback, _room?.ServerNowMs() ?? NowMs());

        bool needsLoad = itemChanged || video != _videoMode;
        bool loadedThisCall = false;
        if (needsLoad)
        {
            loadedThisCall = await LoadSongAsync(playback, video, targetMs).ConfigureAwait(false);
        }

        RunOnUiThread(() =>
        {
            _renderer?.SetRoomCountIn(null);
            _countIn!.Visibility = ViewStates.Gone;

            if (playback.Status == PlaybackStatus.Paused)
            {
                PauseMedia();
            }
            else if (playback.Status == PlaybackStatus.Playing)
            {
                ResumeMedia(targetMs);
            }

            ApplyGuideVolume(playback.GuideVocalVolume);
        });

        // Only the call that actually completed the load may clear the reconnect reload flag.
        if (loadedThisCall)
        {
            _forceReload = false;
        }
    }

    private async Task<bool> LoadSongAsync(PlaybackStateDto playback, bool video, double targetMs)
    {
        SongDto song = playback.CurrentSong!;
        int generation = Interlocked.Increment(ref _loadGeneration);
        bool acquired = false;

        try
        {
            await _loadGate.WaitAsync(_cts.Token).ConfigureAwait(false);
            acquired = true;

            if (generation != Volatile.Read(ref _loadGeneration))
            {
                return false;
            }

            if (video)
            {
                EnsureEngineStarted();
                RunOnUiThread(() =>
                {
                    _renderer!.Visibility = ViewStates.Gone;
                    _video!.Visibility = ViewStates.Visible;
                });

                bool shouldPlay = playback.Status == PlaybackStatus.Playing;
                await RunOnUiThreadAsync(() => _video!.Prepare(
                    this,
                    _settings.ApiUrl($"/api/songs/{song.Id}/video"),
                    (long)targetMs,
                    shouldPlay));

                _videoMode = true;
                _loadedQueueItemId = playback.CurrentQueueItemId;
                _currentSong = song;
                _hardSeekUsed = false;
                _appliedVideoRate = 1.0;
                _videoPacing.Reset();
                _playerPaused = !shouldPlay;
                return true;
            }

            string directory = Path.Combine(CacheDir!.AbsolutePath, "songs", song.Id.ToString());
            Directory.CreateDirectory(directory);
            string instrumental = Path.Combine(directory, "instrumental.opus");
            string guide = Path.Combine(directory, "vocals.opus");
            string lyrics = Path.Combine(directory, "lyrics.json");

            await EnsureDownloadedAsync(_settings.ApiUrl($"/api/songs/{song.Id}/instrumental"), instrumental)
                .ConfigureAwait(false);
            if (generation != Volatile.Read(ref _loadGeneration))
            {
                return false;
            }

            await EnsureDownloadedAsync(_settings.ApiUrl($"/api/songs/{song.Id}/vocals"), guide)
                .ConfigureAwait(false);
            if (generation != Volatile.Read(ref _loadGeneration))
            {
                return false;
            }

            await EnsureDownloadedAsync(_settings.ApiUrl($"/api/songs/{song.Id}/lyrics"), lyrics)
                .ConfigureAwait(false);
            if (generation != Volatile.Read(ref _loadGeneration))
            {
                return false;
            }

            LyricsDocument document = LyricsLoader.LoadFile(lyrics);
            EnsureEngineStarted();
            AudioEngine.SetSource(AudioEngine.SourceStems);
            int trackResult = AudioEngine.LoadTrack(instrumental, targetMs);
            int guideResult = trackResult == 0 ? AudioEngine.LoadGuide(guide) : trackResult;
            if (trackResult != 0 || guideResult != 0)
            {
                ShowNotice("The song's multitrack media could not be loaded.");
                return false;
            }

            _instrumentalPath = instrumental;
            _guidePath = guide;
            _loadTargetMs = targetMs;
            _calibrated = false;
            _calibrationOffsetMs = 0.0;
            _videoMode = false;
            _loadedQueueItemId = playback.CurrentQueueItemId;
            _currentSong = song;
            _playerPaused = playback.Status != PlaybackStatus.Playing;

            await RunOnUiThreadAsync(() =>
            {
                _video?.StopVideo();
                _video!.Visibility = ViewStates.Gone;
                _renderer!.Visibility = ViewStates.Visible;
                _renderer.Load(document);
            }).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn(Tag, ex.Message);
            ShowNotice("The song's media could not be downloaded.");
            return false;
        }
        finally
        {
            if (acquired)
            {
                _loadGate.Release();
            }
        }
    }

    private void ResumeMedia(double targetMs)
    {
        EnsureEngineStarted();
        if (_videoMode)
        {
            _video?.Play();
            _playerPaused = false;
            return;
        }

        if (_playerPaused)
        {
            if (_instrumentalPath is not null && _guidePath is not null)
            {
                AudioEngine.SetSource(AudioEngine.SourceStems);
                AudioEngine.LoadTrack(_instrumentalPath, targetMs);
                AudioEngine.LoadGuide(_guidePath);
                _loadTargetMs = targetMs;
                _calibrated = false;
                _calibrationOffsetMs = 0.0;
            }

            _playerPaused = false;
        }
    }

    private void PauseMedia()
    {
        if (_videoMode)
        {
            _video?.Pause();
            _playerPaused = true;
            return;
        }

        AudioEngine.Stop();
        _engineRunning = false;
        _playerPaused = true;
    }

    private void StopMedia()
    {
        _video?.StopVideo();
        if (_video is not null)
        {
            _video.Visibility = ViewStates.Gone;
        }

        AudioEngine.Stop();
        _engineRunning = false;
        _videoMode = false;
        _loadedQueueItemId = null;
        _currentSong = null;
        _playerPaused = false;
        _calibrated = false;
        _calibrationOffsetMs = 0.0;
        _hardSeekUsed = false;
        _appliedVideoRate = 1.0;
        _videoPacing.Reset();
        _renderer?.Clear();
        if (_renderer is not null)
        {
            _renderer.Visibility = ViewStates.Visible;
        }
    }

    private void EnsureEngineStarted()
    {
        if (_engineRunning)
        {
            return;
        }

        try
        {
            int result = AudioEngine.Start();
            if (result != 0)
            {
                ShowNotice(FormattableString.Invariant($"Audio engine failed to start ({result})."));
                return;
            }

            _engineRunning = true;
            ApplyGuideVolume(_guideVolumePercent / 100.0);
        }
        catch (Java.Lang.UnsatisfiedLinkError ex)
        {
            Android.Util.Log.Error(Tag, ex.Message ?? ex.ToString());
            ShowNotice("The native audio engine is unavailable.");
        }
        catch (InvalidOperationException ex)
        {
            Android.Util.Log.Error(Tag, ex.Message);
            ShowNotice("The native audio engine is unavailable.");
        }
    }

    private void RenderTick()
    {
        if (_disposed)
        {
            return;
        }

        double engineMs = AudioEngine.PositionMs;
        if (!_videoMode && !_calibrated && _loadTargetMs > 0 && engineMs > 0)
        {
            _calibrationOffsetMs = _loadTargetMs - engineMs;
            _calibrated = true;
        }

        double renderMs = _videoMode
            ? _video?.PositionMs ?? 0.0
            : engineMs + (_calibrated ? _calibrationOffsetMs : 0.0);

        _renderer?.SetTimeMs(renderMs);
        if (_videoMode)
        {
            UpdateVideoPacing();
        }

        CheckSongEnd(renderMs);
        _handler.PostDelayed(_renderRunnable, RenderIntervalMs);
    }

    private void UpdateVideoPacing()
    {
        PlaybackStateDto? playback = _room?.State.Playback;
        if (_video is null || !VideoPacing.IsYouTubePlayback(playback))
        {
            return;
        }

        // Pacing is only meaningful while playing. Reset the nudge state so a paused in-band
        // window cannot resume with a stale rate (re-audit nit).
        if (playback!.Status != PlaybackStatus.Playing)
        {
            _videoPacing.Reset();
            _video.Pause();
            return;
        }

        double now = NowMs();
        double serverNow = _room?.ServerNowMs() ?? now;
        VideoCorrection correction = _videoPacing.Next(
            playback,
            _video.PositionMs,
            serverNow,
            now);

        if (correction.SeekMs is double seekMs && !_hardSeekUsed)
        {
            _video.SeekTo((long)seekMs);
            _video.SetRate(1.0);
            _appliedVideoRate = 1.0;
            _hardSeekUsed = true;
        }
        else
        {
            if (Math.Abs(correction.Rate - _appliedVideoRate) > 1e-9)
            {
                _video.SetRate(correction.Rate);
                _appliedVideoRate = correction.Rate;
            }

            _video.Play();
        }
    }

    private void CheckSongEnd(double renderMs)
    {
        PlaybackStateDto? playback = _room?.State.Playback;
        if (playback?.CurrentQueueItemId is not Guid queueItemId
            || playback.CurrentSong is not SongDto song
            || playback.Status != PlaybackStatus.Playing)
        {
            return;
        }

        double position = _videoMode ? _video?.PositionMs ?? 0.0 : renderMs;
        if (VideoPacing.ReachedEnd(position, song.DurationMs))
        {
            _ = ReportEndedAsync(queueItemId);
        }
    }

    private void OnVideoEnded()
    {
        if (_room?.State.Playback?.CurrentQueueItemId is Guid queueItemId)
        {
            _ = ReportEndedAsync(queueItemId);
        }
    }

    private async Task ReportEndedAsync(Guid queueItemId)
    {
        try
        {
            if (_room is not null)
            {
                await _room.ReportSongEndedAsync(queueItemId, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn(Tag, ex.Message);
        }
    }

    private void ApplyCountdownTick(CountdownDto tick)
    {
        int totalBeats = _room?.State.Countdown?.TotalBeats ?? Math.Max(4, tick.RemainingBeats);
        _renderer?.SetRoomCountIn(tick.RemainingBeats, totalBeats);
        if (_countIn is not null)
        {
            _countIn.Text = tick.RemainingBeats.ToString(CultureInfo.InvariantCulture);
            _countIn.Visibility = ViewStates.Visible;
        }
    }

    private void ApplyGuideVolume(double volume)
    {
        double clamped = Math.Clamp(volume, 0.0, 1.0);
        _guideVolumePercent = (int)Math.Round(clamped * 100.0);
        AudioEngine.SetGuideVocalGain((float)clamped);
        RunOnUiThread(() =>
        {
            if (_guideBar is not null)
            {
                _guideBar.Progress = _guideVolumePercent;
            }
        });
    }

    private void ChangeGuideVolume(int delta)
    {
        int next = Math.Clamp(_guideVolumePercent + delta, 0, 100);
        ApplyGuideVolume(next / 100.0);
        _ = _room?.SetGuideVocalVolumeAsync(next / 100.0);
    }

    private void TogglePlayPause()
    {
        PlaybackStateDto? playback = _room?.State.Playback;
        if (playback is null)
        {
            return;
        }

        if (playback.Status == PlaybackStatus.Playing)
        {
            _ = _room?.PausePlaybackAsync();
        }
        else if (playback.Status == PlaybackStatus.Paused)
        {
            _ = _room?.ResumePlaybackAsync();
        }
    }

    private void ToggleCornerQr()
    {
        if (_cornerQr is null)
        {
            return;
        }

        _cornerQr.Visibility = _cornerQr.Visibility == ViewStates.Visible
            ? ViewStates.Gone
            : ViewStates.Visible;
    }

    private async Task LoadCornerQrAsync(string code)
    {
        try
        {
            using var response = await _http
                .GetAsync(_settings.ApiUrl($"/api/rooms/{code}/qr"), _cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            using Stream stream = await response.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
            Bitmap? bitmap = BitmapFactory.DecodeStream(stream);
            if (bitmap is null)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                Bitmap? previous = _qrBitmap;
                _qrBitmap = bitmap;
                _cornerQrImage?.SetImageBitmap(bitmap);
                previous?.Recycle();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn(Tag, ex.Message);
        }
    }

    private void ShowNotice(string message)
    {
        if (_notice is null)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            _notice.Text = message;
            _notice.Visibility = ViewStates.Visible;
        });
    }

    private void ClearNotice()
    {
        if (_notice is null)
        {
            return;
        }

        _notice.Text = string.Empty;
        _notice.Visibility = ViewStates.Gone;
    }

    private async Task EnsureDownloadedAsync(string url, string path)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return;
        }

        using HttpResponseMessage response = await _http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _cts.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        string temporary = path + ".part";
        await using (Stream source = await response.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false))
        await using (var destination = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await source.CopyToAsync(destination, _cts.Token).ConfigureAwait(false);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private Task RunOnUiThreadAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    private static void EnsureMicrophonePermission(Activity activity)
    {
        if (activity.CheckSelfPermission(Android.Manifest.Permission.RecordAudio) == Permission.Granted)
        {
            return;
        }

        activity.RequestPermissions([Android.Manifest.Permission.RecordAudio], MicPermissionRequest);
    }

    private static double NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private int Dp(float value) => (int)((value * (Resources?.DisplayMetrics?.Density ?? 1.0f)) + 0.5f);
}

#pragma warning restore CA2000
#pragma warning restore CA1031
#pragma warning restore CA1812
