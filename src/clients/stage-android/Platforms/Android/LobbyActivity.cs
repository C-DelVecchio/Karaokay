using System.Text.Json;

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;

using Karaokay.Stage.Core.Settings;

using OperationCanceledException = System.OperationCanceledException;

namespace Karaokay.Stage;

#pragma warning disable CA1812 // Instantiated by the Android runtime.

/// <summary>
/// Leanback launcher (Slice 8). Shows the configured server, creates a room or joins a typed code,
/// and renders the server's QR PNG large enough for a phone to scan. OK on the stage button opens
/// <see cref="StageActivity"/>.
/// </summary>
[Activity(
    Name = "com.karaokay.stage.LobbyActivity",
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
        ConfigChanges.KeyboardHidden | ConfigChanges.UiMode)]
internal sealed class LobbyActivity : Activity
{
    private const string Tag = "KaraokayLobby";
    private const string RoomCodeAlphabet = "ABCDEFGHJKLMNPRSTUVWXYZ";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly CancellationTokenSource _cts = new();

    private StageSettings _settings = StageSettings.Default;
    private TextView? _statusLabel;
    private TextView? _codeLabel;
    private EditText? _codeEntry;
    private ImageView? _qrImage;
    private Button? _createButton;
    private Button? _joinButton;
    private Button? _startButton;
    private Bitmap? _qrBitmap;
    private string? _roomCode;
    private bool _busy;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        _settings = StageSettingsLoader.Load(this);

        var root = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
        };
        root.SetGravity(GravityFlags.CenterHorizontal);
        root.SetPadding(Dp(48), Dp(32), Dp(48), Dp(32));
        root.SetBackgroundColor(Color.Black);

        var title = CreateLabel("Karaokay Stage", 42, Color.White, true);
        root.AddView(title, MatchWrap());

        var serverLabel = CreateLabel($"Server: {_settings.ServerBaseUrl}", 16, Color.LightGray, false);
        root.AddView(serverLabel, MatchWrap());

        _statusLabel = CreateLabel("Create a room or enter a code.", 18, Color.LightGray, false);
        _statusLabel.SetPadding(0, Dp(12), 0, Dp(8));
        root.AddView(_statusLabel, MatchWrap());

        _codeLabel = CreateLabel("----", 72, Color.White, true);
        _codeLabel.SetPadding(0, Dp(4), 0, Dp(12));
        root.AddView(_codeLabel, MatchWrap());

        _qrImage = new ImageView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(220), Dp(220)),
        };
        _qrImage.SetScaleType(ImageView.ScaleType.FitCenter);
        _qrImage.SetBackgroundColor(Color.White);
        root.AddView(_qrImage, new LinearLayout.LayoutParams(Dp(220), Dp(220))
        {
            Gravity = GravityFlags.CenterHorizontal,
        });

        _codeEntry = new EditText(this)
        {
            Hint = "CODE",
            InputType = Android.Text.InputTypes.ClassText | (Android.Text.InputTypes)0x00001000,
        };
        _codeEntry.SetTextColor(Color.White);
        _codeEntry.SetHintTextColor(Color.Gray);
        _codeEntry.SetTextSize(ComplexUnitType.Sp, 28.0f);
        _codeEntry.Gravity = GravityFlags.Center;
        var entryParams = new LinearLayout.LayoutParams(Dp(220), ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.CenterHorizontal,
        };
        entryParams.TopMargin = Dp(16);
        root.AddView(_codeEntry, entryParams);

        var buttons = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
        };
        buttons.SetGravity(GravityFlags.CenterHorizontal);
        buttons.SetPadding(0, Dp(16), 0, 0);

        _createButton = CreateButton("Create room");
        _createButton.Click += (_, _) => _ = CreateRoomAsync();
        buttons.AddView(_createButton, ButtonParams());

        _joinButton = CreateButton("Join code");
        _joinButton.Click += (_, _) => _ = JoinRoomAsync();
        buttons.AddView(_joinButton, ButtonParams());

        _startButton = CreateButton("Start stage");
        _startButton.Enabled = false;
        _startButton.Click += (_, _) => OpenStage();
        buttons.AddView(_startButton, ButtonParams());

        root.AddView(buttons, MatchWrap());

        var hint = CreateLabel(
            "D-pad: choose a button, press OK. Edit the code and choose Join code. settings.json sets the server URL.",
            14,
            Color.Gray,
            false);
        hint.SetPadding(0, Dp(16), 0, 0);
        root.AddView(hint, MatchWrap());

        SetContentView(root);
        _codeEntry.RequestFocus();
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (keyCode == Keycode.Back && _busy)
        {
            return true;
        }

        return base.OnKeyDown(keyCode, e);
    }

    protected override void OnDestroy()
    {
        _cts.Cancel();
        _cts.Dispose();
        _http.Dispose();
        _qrBitmap?.Recycle();
        _qrBitmap = null;
        base.OnDestroy();
    }

    private async Task CreateRoomAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, "Creating room...");
        try
        {
            using var response = await _http
                .PostAsync(_settings.ApiUrl("/api/rooms"), content: null, _cts.Token)
                .ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                SetStatus($"Room creation failed ({(int)response.StatusCode}).");
                return;
            }

            CreateRoomResponse? created = JsonSerializer.Deserialize<CreateRoomResponse>(json, JsonOptions);
            if (created is null || string.IsNullOrWhiteSpace(created.Code))
            {
                SetStatus("Room creation returned no code.");
                return;
            }

            await ShowRoomAsync(created.Code).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            Log.Warn(Tag, ex.Message);
            SetStatus("Server unreachable. Check settings.json and the server URL.");
        }
        finally
        {
            SetBusy(false, _roomCode is null ? "Create a room or enter a code." : null);
        }
    }

    private async Task JoinRoomAsync()
    {
        if (_busy)
        {
            return;
        }

        string code = (_codeEntry?.Text ?? string.Empty).Trim().ToUpperInvariant();
        if (!IsValidCode(code))
        {
            SetStatus("Enter four letters (no I, O or Q).");
            return;
        }

        SetBusy(true, $"Checking room {code}...");
        try
        {
            using var response = await _http
                .GetAsync(_settings.ApiUrl($"/api/rooms/{code}"), _cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                SetStatus($"Room {code} was not found.");
                return;
            }

            await ShowRoomAsync(code).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            Log.Warn(Tag, ex.Message);
            SetStatus("Server unreachable. Check settings.json and the server URL.");
        }
        finally
        {
            SetBusy(false, _roomCode is null ? "Create a room or enter a code." : null);
        }
    }

    private async Task ShowRoomAsync(string code)
    {
        _roomCode = code;
        RunOnUiThread(() =>
        {
            _codeLabel!.Text = code;
            _startButton!.Enabled = true;
            SetStatus($"Room {code} ready. Press Start stage.");
        });

        await LoadQrAsync(code).ConfigureAwait(false);
    }

    private async Task LoadQrAsync(string code)
    {
        try
        {
            using var response = await _http
                .GetAsync(_settings.ApiUrl($"/api/rooms/{code}/qr"), _cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                SetStatus("QR image unavailable.");
                return;
            }

            using Stream stream = await response.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
            Bitmap? bitmap = BitmapFactory.DecodeStream(stream);
            if (bitmap is null)
            {
                SetStatus("QR image could not be decoded.");
                return;
            }

            RunOnUiThread(() =>
            {
                Bitmap? previous = _qrBitmap;
                _qrBitmap = bitmap;
                _qrImage!.SetImageBitmap(bitmap);
                previous?.Recycle();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            Log.Warn(Tag, ex.Message);
            SetStatus("QR image could not be downloaded.");
        }
    }

    private void OpenStage()
    {
        if (_roomCode is null)
        {
            return;
        }

        var intent = new Intent(this, typeof(StageActivity));
        intent.PutExtra(StageActivity.ExtraRoomCode, _roomCode);
        StartActivity(intent);
    }

    private void SetBusy(bool busy, string? status)
    {
        RunOnUiThread(() =>
        {
            _busy = busy;
            if (_createButton is not null)
            {
                _createButton.Enabled = !busy;
            }

            if (_joinButton is not null)
            {
                _joinButton.Enabled = !busy;
            }

            if (_startButton is not null)
            {
                _startButton.Enabled = !busy && _roomCode is not null;
            }

            if (status is not null)
            {
                SetStatus(status);
            }
        });
    }

    private void SetStatus(string? status)
    {
        if (status is null)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_statusLabel is not null)
            {
                _statusLabel.Text = status;
            }
        });
    }

    private static bool IsValidCode(string code)
    {
        if (code.Length != 4)
        {
            return false;
        }

        foreach (char character in code)
        {
            if (!RoomCodeAlphabet.Contains(character, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private TextView CreateLabel(string text, float sizeSp, Color color, bool bold)
    {
        var label = new TextView(this);
        label.Text = text;
        label.SetTextColor(color);
        label.SetTextSize(ComplexUnitType.Sp, sizeSp);
        if (bold)
        {
            label.SetTypeface(null, TypefaceStyle.Bold);
        }

        return label;
    }

    private Button CreateButton(string text)
    {
        var button = new Button(this);
        button.Text = text;
        button.Focusable = true;
        return button;
    }

    private LinearLayout.LayoutParams ButtonParams()
    {
        var parameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent);
        parameters.LeftMargin = Dp(8);
        parameters.RightMargin = Dp(8);
        return parameters;
    }

    private static LinearLayout.LayoutParams MatchWrap()
        => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

    private int Dp(float value) => (int)((value * (Resources?.DisplayMetrics?.Density ?? 1.0f)) + 0.5f);

    private sealed record CreateRoomResponse(string Code, string RoomId);
}

#pragma warning restore CA1812
