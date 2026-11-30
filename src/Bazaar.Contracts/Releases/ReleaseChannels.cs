namespace Bazaar.Contracts.Releases;

/// <summary>
/// The four release channels: LTSC, Stable, Beta and Nightly (owner decision, 2026-11-30; doc 49 section 6). The wire value
/// is the exact <c>update.channel</c> setting value (doc 30 section 5), so the names are case-sensitive. Alpha and
/// Latest-Commit are gone; Nightly carries the daily main builds. <c>lts</c> is still accepted when read (see the client
/// UpdateChannel) so older installs keep working.
/// </summary>
public static class ReleaseChannels
{
    /// <summary>One major, security and critical fixes only; versions carry no pre-release suffix.</summary>
    public const string Ltsc = "LTSC";

    /// <summary>Tags with no pre-release suffix.</summary>
    public const string Stable = "Stable";

    /// <summary>Tags with a <c>-beta.N</c> or <c>-rc.N</c> suffix.</summary>
    public const string Beta = "Beta";

    /// <summary>One build per day from <c>main</c>, <c>-dev.N</c> suffix (doc 49 section 6). Never a production default.</summary>
    public const string Nightly = "Nightly";

    /// <summary>Every known channel name.</summary>
    public static IReadOnlyList<string> All { get; } = [Ltsc, Stable, Beta, Nightly];

    /// <summary>True when <paramref name="channel"/> is exactly one of the known names.</summary>
    public static bool IsKnown(string? channel) => channel is not null && All.Contains(channel);
}
