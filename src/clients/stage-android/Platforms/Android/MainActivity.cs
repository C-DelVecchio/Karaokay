using Android.App;
using Android.Content.PM;
using Android.Hardware.Usb;
using Android.OS;
using Android.Views;
using Android.Widget;
using Android.Util;

using Karaokay.Stage.Audio;
using Karaokay.Stage.Stage;

#pragma warning disable CA2000 // Views are owned by the content hierarchy and disposed with the Activity.
namespace Karaokay.Stage;

#pragma warning disable CA1812 // Instantiated by the Android runtime, not by code.

/// <summary>
/// Minimal leanback debug host for the Slice 7 engine. It requests RECORD_AUDIO,
/// starts the USB-in -> HDMI-out engine, and hosts <see cref="DriftStatsOverlay"/>.
/// The real stage UI (renderer, lobby, video mode) is Slice 8.
/// </summary>
[Activity(
    Name = "com.karaokay.stage.MainActivity",
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
        ConfigChanges.KeyboardHidden | ConfigChanges.UiMode)]
internal sealed class MainActivity : Activity
#pragma warning restore CA1812
{
    private const string Tag = "KaraokayStage";
    private const int MicPermissionRequest = 1001;
    private const int UsbAudioClass = 1; // USB_CLASS_AUDIO from the USB specification.

    private DriftStatsOverlay? _overlay;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        var root = new FrameLayout(this);
        var overlay = new DriftStatsOverlay(this);
        root.AddView(overlay, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        var hint = new TextView(this)
        {
            Text = GetString(Resource.String.overlay_hint),
        };
        hint.SetTextColor(Android.Graphics.Color.Argb(180, 255, 255, 255));
        hint.SetTextSize(Android.Util.ComplexUnitType.Sp, 12.0f);
        hint.SetPadding(24, 24, 24, 24);

        var hintLayout = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.Start,
        };
        root.AddView(hint, hintLayout);

        SetContentView(root);
        _overlay = overlay;

        EnsureMicrophonePermission();
        LogUsbAudioDevices();
    }

    protected override void OnResume()
    {
        base.OnResume();
        StartEngine();
    }

    protected override void OnPause()
    {
        _overlay?.StopPolling();
        AudioEngine.Stop();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _overlay?.Dispose();
        _overlay = null;
        base.OnDestroy();
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (keyCode is Keycode.DpadCenter or Keycode.Enter or Keycode.Menu)
        {
            _overlay?.ToggleVisibility();
            return true;
        }

        return base.OnKeyDown(keyCode, e);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
        Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != MicPermissionRequest)
        {
            return;
        }

        bool granted = grantResults.Length > 0 && grantResults[0] == Permission.Granted;
        Log.Info(Tag, granted ? "RECORD_AUDIO granted" : "RECORD_AUDIO denied; music only");

        // The engine opens the input stream at start, so restart it to pick up
        // the permission we just received.
        AudioEngine.Stop();
        StartEngine();
    }

    private void EnsureMicrophonePermission()
    {
        if (CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
        {
            return;
        }

        RequestPermissions(new[] { Manifest.Permission.RecordAudio }, MicPermissionRequest);
    }

    private void StartEngine()
    {
        try
        {
            int result = AudioEngine.Start();
            if (result != 0)
            {
                Log.Warn(Tag, FormattableString.Invariant($"engine_start failed: {result}"));
            }
            else
            {
                _overlay?.StartPolling();
            }
        }
        catch (Java.Lang.UnsatisfiedLinkError ex)
        {
            Log.Error(Tag,
                FormattableString.Invariant($"libkaraoke-audio could not be loaded: {ex.Message}"));
        }
        catch (InvalidOperationException ex)
        {
            Log.Error(Tag,
                FormattableString.Invariant($"native engine unavailable: {ex.Message}"));
        }
    }

    /// <summary>
    /// USB audio capture is mediated by the Android audio HAL (Oboe/AAudio), so
    /// no UsbManager permission is needed for the microphone. Enumeration is
    /// kept for the on-device checklist so the debug log names the device.
    /// </summary>
    private void LogUsbAudioDevices()
    {
        UsbManager? manager = GetSystemService(UsbService) as UsbManager;
        var devices = manager?.DeviceList;
        if (devices is null)
        {
            Log.Info(Tag, "no USB manager / device list");
            return;
        }

        foreach (var device in devices.Values)
        {
            if (device is null)
            {
                continue;
            }

            bool hasAudioInterface = false;
            for (int i = 0; i < device.InterfaceCount; i++)
            {
                using var iface = device.GetInterface(i);
                if (iface is not null && iface.InterfaceClass == UsbAudioClass)
                {
                    hasAudioInterface = true;
                }
            }

            Log.Info(Tag, FormattableString.Invariant(
                $"USB device {device.DeviceName} vid=0x{device.VendorId:X4} pid=0x{device.ProductId:X4} audioInterface={hasAudioInterface}"));
        }
    }
}

#pragma warning restore CA2000
