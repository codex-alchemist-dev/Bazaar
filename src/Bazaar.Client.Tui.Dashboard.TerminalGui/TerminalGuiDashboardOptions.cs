namespace Bazaar.Client.Tui.Dashboard.TerminalGui;

/// <summary>
/// Settings of the full-screen dashboard. <see cref="RefreshSeconds"/> is <c>Bazaar:Tui:RefreshSeconds</c> (a shipped default, not a
/// decision, doc 58 4c): the body is read again that often, as well as on each key.
/// </summary>
/// <param name="RefreshSeconds">Seconds between timed refreshes. Null or out of range is clamped to 1 to 60; unset is 5.</param>
/// <param name="BellEnabled">Whether a serious failure rings the terminal bell once (doc 58 section 3a).</param>
/// <param name="Bell">Replaces the bell, for tests; null rings the terminal's own.</param>
public sealed record TerminalGuiDashboardOptions(int? RefreshSeconds = null, bool BellEnabled = true, Action? Bell = null)
{
    public const int DefaultRefreshSeconds = 5;
    public const int MinRefreshSeconds = 1;
    public const int MaxRefreshSeconds = 60;

    /// <summary>The refresh period, with the default for an unset value and the clamp for a value outside 1 to 60.</summary>
    public TimeSpan RefreshInterval => TimeSpan.FromSeconds(
        Math.Clamp(RefreshSeconds ?? DefaultRefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds));
}
