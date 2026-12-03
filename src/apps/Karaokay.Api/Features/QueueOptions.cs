namespace Karaokay.Api.Features;

/// <summary>
/// Queue admission limits (docs/ARCHITECTURE.md §7, Slice 8). The cap is an admission guard, not a
/// snapshot limit: a room may never grow past <see cref="MaxQueueLength"/> new items, while snapshots
/// keep returning the full queue so display state is never silently truncated. A non-positive value
/// disables the cap.
/// </summary>
public sealed class QueueOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Queue";

    /// <summary>Maximum total queue length accepted for a room. <c>&lt;= 0</c> disables the cap.</summary>
    public int MaxQueueLength { get; set; } = 50;

    /// <summary>True when the admission cap should reject new items.</summary>
    public bool AdmissionCapEnabled => MaxQueueLength > 0;
}
