namespace Bazaar.Server.Components.Remote;

/// <summary>
/// Token lifetimes (docs/design/32-remote-access-auth-and-privacy.md, section 5 and Settings: <c>auth.access_token_minutes</c>,
/// <c>auth.refresh_sliding_days</c>, <c>auth.refresh_absolute_days</c>). The defaults are the shipped values. The settings
/// registry (doc 03) is not built yet, so the host binds these through options; a change is audited when it lands there.
/// </summary>
public sealed class RemoteTokenOptions
{
    /// <summary>
    /// Longest access token lifetime accepted, in minutes (one day). Bounded so a lifetime cannot overflow the clock arithmetic
    /// that issues and checks tokens. Proposed bound, not from doc 32: the owner should confirm it.
    /// </summary>
    public const int MaxAccessTokenMinutes = 24 * 60;

    /// <summary>
    /// Longest refresh credential lifetime accepted, in days (ten years), for both the sliding and the absolute lifetime. Bounded so a
    /// lifetime cannot overflow the clock arithmetic. Proposed bound, not from doc 32: the owner should confirm it.
    /// </summary>
    public const int MaxRefreshDays = 3650;

    /// <summary>Access token lifetime in minutes (<c>auth.access_token_minutes</c>).</summary>
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>Refresh credential sliding lifetime in days, from each rotation (<c>auth.refresh_sliding_days</c>).</summary>
    public int RefreshSlidingDays { get; set; } = 30;

    /// <summary>Refresh credential lifetime cap in days, from the first credential of a device (<c>auth.refresh_absolute_days</c>).</summary>
    public int RefreshAbsoluteDays { get; set; } = 90;

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> when a value is not usable.</summary>
    public void Validate()
    {
        if (AccessTokenMinutes < 1 || AccessTokenMinutes > MaxAccessTokenMinutes)
            throw new ArgumentOutOfRangeException(nameof(AccessTokenMinutes), AccessTokenMinutes, $"The access token lifetime must be from 1 to {MaxAccessTokenMinutes} minutes.");
        if (RefreshSlidingDays < 1 || RefreshSlidingDays > MaxRefreshDays)
            throw new ArgumentOutOfRangeException(nameof(RefreshSlidingDays), RefreshSlidingDays, $"The refresh sliding lifetime must be from 1 to {MaxRefreshDays} days.");
        if (RefreshAbsoluteDays < RefreshSlidingDays || RefreshAbsoluteDays > MaxRefreshDays)
            throw new ArgumentOutOfRangeException(nameof(RefreshAbsoluteDays), RefreshAbsoluteDays, $"The absolute refresh lifetime must be from the sliding lifetime to {MaxRefreshDays} days.");
    }
}
