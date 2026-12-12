using Bazaar.Client.Tui.Dashboard;

namespace Bazaar.Server.OpsFeed.Abstractions;

/// <summary>
/// The operator's settings for the ops feed (docs/design/58-server-tui.md work package 4c), read from <c>Bazaar:Ops:Feed</c>. The feed is
/// off unless <see cref="Enabled"/> is true. <see cref="LogMinimumLevel"/> is the lowest level written to the TUI's log file;
/// <see cref="KodoPollSeconds"/> is how often Kodo's overall state is read, clamped to the range below.
/// </summary>
public sealed record OpsFeedOptions(
    bool Enabled = false,
    OpsLogLevel LogMinimumLevel = OpsLogLevel.Information,
    int KodoPollSeconds = OpsFeedOptions.DefaultKodoPollSeconds)
{
    public const string EnabledKey = "Bazaar:Ops:Feed:Enabled";
    public const string LogMinimumLevelKey = "Bazaar:Ops:Feed:LogMinimumLevel";
    public const string KodoPollSecondsKey = "Bazaar:Ops:Feed:KodoPollSeconds";

    public const int DefaultKodoPollSeconds = 15;
    public const int MinKodoPollSeconds = 5;
    public const int MaxKodoPollSeconds = 300;
}
