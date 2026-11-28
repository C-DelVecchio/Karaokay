namespace Karaokay.Api.Features;

/// <summary>
/// Per-IP room-creation limit (docs/ARCHITECTURE.md §7, Slice 6). The production default is six
/// rooms per ten minutes; a non-positive <see cref="PermitLimit"/> disables the policy, which the
/// Playwright lane uses to keep its long room flows under one bucket.
/// </summary>
public sealed class RoomRateLimitOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "RoomRateLimit";

    /// <summary>Rooms a single IP may create per window. <c>&lt;= 0</c> disables the policy.</summary>
    public int PermitLimit { get; set; } = 6;

    /// <summary>Fixed window length in minutes; must be positive.</summary>
    public int WindowMinutes { get; set; } = 10;

    /// <summary>True when the policy should limit requests.</summary>
    public bool Enabled => PermitLimit > 0;

    /// <summary>Window length, defensively defaulting to ten minutes when unvalidated.</summary>
    public TimeSpan Window => WindowMinutes > 0
        ? TimeSpan.FromMinutes(WindowMinutes)
        : TimeSpan.FromMinutes(10);
}
