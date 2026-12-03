using Karaokay.Contracts.Hubs;

namespace Karaokay.Stage.Core.Sync;

/// <summary>One wall-clock offset observation.</summary>
public readonly record struct ClockSample(double OffsetMs, double RttMs);

/// <summary>
/// Wall-clock offset estimation over SignalR (docs/ARCHITECTURE.md §5.3, layer 1). This is a
/// literal port of <c>src/clients/web/src/lib/signalr/clockSync.ts</c>.
/// </summary>
public static class ClockSync
{
    /// <summary>Samples retained for the best-of-window selection.</summary>
    public const int SampleCount = 8;

    /// <summary>At least two independent exchanges must agree before the offset is trusted.</summary>
    public const int MinAcceptedSamples = 2;

    /// <summary>Steady-state sampling cadence once the startup burst has filled the window.</summary>
    public const int IntervalMs = 5_000;

    /// <summary>Startup burst sample count.</summary>
    public const int WarmupSamples = 4;

    /// <summary>Startup burst spacing.</summary>
    public const int WarmupSpacingMs = 500;

    /// <summary>A response slower than this is discarded outright.</summary>
    public const int MaxRttMs = 5_000;

    /// <summary>Samples slower than this are not usable for alignment.</summary>
    public const int MaxAlignmentRttMs = 250;

    /// <summary>
    /// Computes one offset sample from a Pong. Returns <c>null</c> for a mismatched echo, a
    /// non-finite value, a negative RTT, or an implausibly slow response.
    /// </summary>
    public static ClockSample? ComputeClockSample(double sentAtMs, Pong? pong, double receivedAtMs)
    {
        if (!double.IsFinite(sentAtMs) || pong is null || !double.IsFinite(pong.T1)
            || !double.IsFinite(pong.T2) || !double.IsFinite(receivedAtMs))
        {
            return null;
        }

        // The echo must be the t1 this client sent, otherwise the sample belongs to another exchange.
        if (pong.T1 != sentAtMs)
        {
            return null;
        }

        double rttMs = receivedAtMs - sentAtMs;
        if (rttMs < 0 || rttMs > MaxRttMs)
        {
            return null;
        }

        return new ClockSample(pong.T2 - (sentAtMs + (rttMs / 2.0)), rttMs);
    }

    /// <summary>Median of a numeric list; empty input yields 0. Test-only helper.</summary>
    public static double Median(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0.0;
        }

        var sorted = values.OrderBy(value => value).ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 0
            ? (sorted[middle - 1] + sorted[middle]) / 2.0
            : sorted[middle];
    }

    /// <summary>Applies the estimated offset to a local timestamp.</summary>
    public static double ServerNowMs(double localNowMs, double offsetMs) => localNowMs + offsetMs;

    /// <summary>
    /// Offset implied by a room-state playback message received at <paramref name="receivedAtLocalMs"/>.
    /// See clockSync.ts for the cancellation proof.
    /// </summary>
    public static double? ReceiptAnchorOffsetMs(double anchorServerMs, double receivedAtLocalMs)
    {
        if (!double.IsFinite(anchorServerMs) || !double.IsFinite(receivedAtLocalMs))
        {
            return null;
        }

        return anchorServerMs - receivedAtLocalMs;
    }
}

/// <summary>Rolling 8-sample best-of-window filter.</summary>
public sealed class ClockOffsetFilter
{
    private readonly List<ClockSample> _samples = new();

    /// <summary>Creates a filter with the documented window size by default.</summary>
    public ClockOffsetFilter(int capacity = ClockSync.SampleCount)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "ClockOffsetFilter capacity must be at least 1.");
        }

        Capacity = capacity;
    }

    /// <summary>Maximum number of retained samples.</summary>
    public int Capacity { get; }

    /// <summary>Number of accepted samples currently in the window.</summary>
    public int Count => _samples.Count;

    /// <summary>True once enough independent exchanges have landed to trust the offset.</summary>
    public bool Confident => _samples.Count >= ClockSync.MinAcceptedSamples;

    /// <summary>Lowest-RTT sample in the window (newest wins ties), or null when empty.</summary>
    public ClockSample? BestSample
    {
        get
        {
            ClockSample? best = null;
            foreach (ClockSample sample in _samples)
            {
                if (best is null || sample.RttMs <= best.Value.RttMs)
                {
                    best = sample;
                }
            }

            return best;
        }
    }

    /// <summary>Snapshot copy, oldest first.</summary>
    public IReadOnlyList<ClockSample> Window => _samples.ToList();

    /// <summary>The trusted best-of-window offset, or 0 until the filter is confident.</summary>
    public double OffsetMs => Confident ? BestSample?.OffsetMs ?? 0.0 : 0.0;

    /// <summary>Adds a sample (null and stall-biased samples are rejected) and trims the window.</summary>
    public bool Add(ClockSample? sample)
    {
        if (sample is null || !double.IsFinite(sample.Value.RttMs) || sample.Value.RttMs < 0)
        {
            return false;
        }

        if (sample.Value.RttMs > ClockSync.MaxAlignmentRttMs)
        {
            return false;
        }

        _samples.Add(sample.Value);
        if (_samples.Count > Capacity)
        {
            _samples.RemoveAt(0);
        }

        return true;
    }

    /// <summary>Clears the window.</summary>
    public void Reset() => _samples.Clear();
}

/// <summary>Options for <see cref="ClockSyncSampler"/>.</summary>
public sealed class ClockSyncSamplerOptions
{
    /// <summary>One Ping invocation; the transport stamps <c>t1</c> immediately before the send.</summary>
    public required Func<Task<Pong?>> Ping { get; init; }

    /// <summary>Local millisecond clock; defaults to <see cref="Environment.TickCount64"/>.</summary>
    public Func<double>? Now { get; init; }

    /// <summary>Steady-state interval.</summary>
    public int IntervalMs { get; init; } = ClockSync.IntervalMs;

    /// <summary>Startup burst sample count.</summary>
    public int WarmupSamples { get; init; } = ClockSync.WarmupSamples;

    /// <summary>Startup burst spacing.</summary>
    public int WarmupSpacingMs { get; init; } = ClockSync.WarmupSpacingMs;

    /// <summary>Optional timer seam; defaults to <see cref="TimerDelayScheduler"/>.</summary>
    public IDelayScheduler? Scheduler { get; init; }

    /// <summary>Called after every accepted sample with the current best-of-window offset.</summary>
    public Action<double, bool>? OnChange { get; init; }
}

/// <summary>
/// Drives the Ping/Pong exchange on a timer and owns the offset filter. Lifecycle is explicit:
/// start after a successful join, stop on reconnect/disconnect/leave. A stop/start pair bumps a
/// generation counter so an in-flight exchange can never install a stale offset.
/// </summary>
public sealed class ClockSyncSampler
{
    private readonly Func<Task<Pong?>> _ping;
    private readonly Func<double> _now;
    private readonly int _intervalMs;
    private readonly int _warmupSamples;
    private readonly int _warmupSpacingMs;
    private readonly IDelayScheduler _scheduler;
    private readonly Action<double, bool>? _onChange;

    private IDisposable? _timer;
    private int _generation;
    private int? _inFlightGeneration;
    private bool _active;
    private int _exchanges;

    /// <summary>Creates a sampler.</summary>
    public ClockSyncSampler(ClockSyncSamplerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _ping = options.Ping ?? throw new ArgumentException("Ping is required.", nameof(options));
        _now = options.Now ?? (() => Environment.TickCount64);
        _intervalMs = options.IntervalMs;
        _warmupSamples = options.WarmupSamples;
        _warmupSpacingMs = options.WarmupSpacingMs;
        _scheduler = options.Scheduler ?? new TimerDelayScheduler();
        _onChange = options.OnChange;
    }

    /// <summary>The rolling offset filter.</summary>
    public ClockOffsetFilter Filter { get; } = new();

    /// <summary>True while the sampler is scheduled.</summary>
    public bool Running => _active;

    /// <summary>The current trusted offset.</summary>
    public double OffsetMs => Filter.OffsetMs;

    /// <summary>True once enough accepted samples exist to trust the offset for alignment.</summary>
    public bool Confident => Filter.Confident;

    /// <summary>Starts the startup burst, then the steady cadence.</summary>
    public void Start()
    {
        if (_active)
        {
            return;
        }

        _active = true;
        _generation++;
        _exchanges = 0;
        Schedule(TimeSpan.Zero);
    }

    /// <summary>Stops sampling and invalidates any in-flight exchange.</summary>
    public void Stop()
    {
        _active = false;
        _generation++;
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Performs exactly one Ping/Pong exchange without touching the timer or the filter.</summary>
    public async Task<ClockSample?> SampleOnceAsync()
    {
        Pong? pong = await _ping().ConfigureAwait(false);
        return ClockSync.ComputeClockSample(pong?.T1 ?? double.NaN, pong, _now());
    }

    private void Schedule(TimeSpan delay)
    {
        _timer?.Dispose();
        _timer = _scheduler.Schedule(delay, TickAsync);
    }

    private async Task TickAsync()
    {
        if (!_active)
        {
            return;
        }

        int generation = _generation;
        if (_inFlightGeneration == generation)
        {
            return;
        }

        _inFlightGeneration = generation;
        ClockSample? sample;
        try
        {
            sample = await SampleOnceAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A dropped invocation is retried on the next cadence.
        catch (Exception)
#pragma warning restore CA1031
        {
            sample = null;
        }
        finally
        {
            // Only the exchange that owns this generation may clear the marker.
            if (_inFlightGeneration == generation)
            {
                _inFlightGeneration = null;
            }
        }

        if (!_active || generation != _generation)
        {
            return;
        }

        if (Filter.Add(sample))
        {
            _onChange?.Invoke(Filter.OffsetMs, Filter.Confident);
        }

        if (sample is not null)
        {
            _exchanges++;
        }

        // Only a successful exchange advances the startup burst. A rejected (stall-biased) sample
        // still counts as an exchange so a slow link cannot pin the sampler to the burst forever.
        TimeSpan nextDelay = sample is not null && _exchanges < _warmupSamples
            ? TimeSpan.FromMilliseconds(_warmupSpacingMs)
            : TimeSpan.FromMilliseconds(_intervalMs);
        Schedule(nextDelay);
    }
}
