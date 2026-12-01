using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;

using Karaokay.Stage.Audio;

namespace Karaokay.Stage.Stage;

/// <summary>
/// Debug overlay for the Slice 7 telemetry: ring fill against the 35 % / 65 %
/// marks and the 50 % target, corrections per second, overruns/underruns and
/// the ground-truth media clock. It polls the wait-free
/// <c>engine_get_drift_stats</c> getter on the UI thread at 10 Hz.
/// </summary>
internal sealed class DriftStatsOverlay : View
{
    private const int PollIntervalMs = 100;
    private const float LowMark = 0.35f;
    private const float HighMark = 0.65f;
    private const float TargetMark = 0.50f;

    private readonly Handler _handler;
    private readonly Java.Lang.Runnable _pollRunnable;
    private readonly Paint _panelPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _barPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _trackPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _markPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _textPaint = new(PaintFlags.AntiAlias);
    private readonly float _density;

    private KaraokeDriftStats _stats;
    private bool _hasStats;
    private bool _polling;
    private bool _disposed;

    public DriftStatsOverlay(Context context)
        : base(context)
    {
        _density = context.Resources?.DisplayMetrics?.Density ?? 1.0f;

        _handler = new Handler(Looper.MainLooper!);
        _pollRunnable = new Java.Lang.Runnable(Poll);

        _panelPaint.SetStyle(Paint.Style.Fill);
        _panelPaint.Color = Color.Argb(210, 8, 12, 16);

        _barPaint.SetStyle(Paint.Style.Fill);
        _barPaint.Color = Color.Argb(255, 76, 175, 80);

        _trackPaint.SetStyle(Paint.Style.Fill);
        _trackPaint.Color = Color.Argb(160, 255, 255, 255);

        _markPaint.SetStyle(Paint.Style.Stroke);
        _markPaint.StrokeWidth = 2.0f * _density;

        _textPaint.SetStyle(Paint.Style.Fill);
        _textPaint.Color = Color.White;
        _textPaint.TextSize = 13.0f * _density;
        _textPaint.SetTypeface(Typeface.Monospace);

        Focusable = false;
        Clickable = false;
        SetWillNotDraw(false);
        Visibility = ViewStates.Visible;
    }

    /// <summary>Shows/hides the overlay and starts/stops the 10 Hz poll.</summary>
    public void ToggleVisibility()
    {
        if (Visibility == ViewStates.Visible)
        {
            Visibility = ViewStates.Gone;
            StopPolling();
        }
        else
        {
            Visibility = ViewStates.Visible;
            StartPolling();
        }
    }

    public void StartPolling()
    {
        if (_polling || _disposed)
        {
            return;
        }

        _polling = true;
        _handler.Post(_pollRunnable);
    }

    public void StopPolling()
    {
        if (_disposed)
        {
            return;
        }

        _polling = false;
        _handler.RemoveCallbacks(_pollRunnable);
    }

    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        if (Visibility == ViewStates.Visible)
        {
            StartPolling();
        }
    }

    protected override void OnDetachedFromWindow()
    {
        StopPolling();
        base.OnDetachedFromWindow();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (canvas is null)
        {
            return;
        }

        float pad = 16.0f * _density;
        float left = pad;
        float right = Width - pad;
        float top = pad;
        float panelBottom = top + 172.0f * _density;

        canvas.DrawRoundRect(left, top, right, panelBottom, 10.0f * _density, 10.0f * _density,
            _panelPaint);

        float barLeft = left + 12.0f * _density;
        float barRight = right - 12.0f * _density;
        float barTop = top + 34.0f * _density;
        float barBottom = barTop + 14.0f * _density;
        float barWidth = barRight - barLeft;

        canvas.DrawText("Karaokay drift telemetry", barLeft, top + 22.0f * _density, _textPaint);
        canvas.DrawRect(barLeft, barTop, barRight, barBottom, _trackPaint);

        if (_hasStats && _stats.RingCapacityFrames > 0)
        {
            float ratio = Math.Clamp(_stats.FillRatio, 0.0f, 1.0f);
            bool inBand = ratio >= LowMark && ratio <= HighMark;
            _barPaint.Color = inBand
                ? Color.Argb(255, 76, 175, 80)
                : Color.Argb(255, 255, 179, 0);
            canvas.DrawRect(barLeft, barTop, barLeft + (barWidth * ratio), barBottom, _barPaint);

            DrawMark(canvas, barLeft, barRight, barTop, barBottom, LowMark, Color.Argb(255, 255, 82, 82));
            DrawMark(canvas, barLeft, barRight, barTop, barBottom, HighMark, Color.Argb(255, 255, 82, 82));
            DrawMark(canvas, barLeft, barRight, barTop, barBottom, TargetMark, Color.White);

            float textTop = barBottom + 18.0f * _density;
            float line = 16.0f * _density;
            canvas.DrawText(
                FormattableString.Invariant(
                    $"ring {_stats.RingFillFrames}/{_stats.RingCapacityFrames} frames  {ratio * 100.0f:0.0} %  (target {_stats.TargetFillFrames})"),
                barLeft, textTop, _textPaint);
            canvas.DrawText(
                FormattableString.Invariant(
                    $"corrections {_stats.CorrectionsLastSecond}/s  total {_stats.CorrectionsTotal}  dup {_stats.DuplicateInserts}  drop {_stats.DroppedSamples}"),
                barLeft, textTop + line, _textPaint);
            canvas.DrawText(
                FormattableString.Invariant(
                    $"overruns {_stats.Overruns}  underruns {_stats.Underruns}  callbacks in/out {_stats.InputCallbacks}/{_stats.OutputCallbacks} ({_stats.CallbackFrames} frames)"),
                barLeft, textTop + (line * 2.0f), _textPaint);
            canvas.DrawText(
                FormattableString.Invariant(
                    $"position {_stats.PositionMs:0.0} ms  {_stats.SampleRate} Hz"),
                barLeft, textTop + (line * 3.0f), _textPaint);
        }
        else
        {
            canvas.DrawText("engine idle - start the engine with a mic attached",
                barLeft, barTop + (30.0f * _density), _textPaint);
        }
    }

    private void DrawMark(Canvas canvas, float barLeft, float barRight, float barTop,
        float barBottom, float ratio, Color color)
    {
        _markPaint.Color = color;
        float x = barLeft + ((barRight - barLeft) * ratio);
        canvas.DrawLine(x, barTop - (4.0f * _density), x, barBottom + (4.0f * _density),
            _markPaint);
    }

    private void Poll()
    {
        if (!_polling || _disposed)
        {
            return;
        }

        _hasStats = AudioEngine.TryGetDriftStats(out _stats);
        Invalidate();
        _handler.PostDelayed(_pollRunnable, PollIntervalMs);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _polling = false;
            _handler.RemoveCallbacks(_pollRunnable);
            _pollRunnable.Dispose();
            _barPaint.Dispose();
            _panelPaint.Dispose();
            _trackPaint.Dispose();
            _markPaint.Dispose();
            _textPaint.Dispose();
            _handler.Dispose();
        }

        base.Dispose(disposing);
    }
}
