namespace Bazaar.Client.Updates;

/// <summary>
/// The release channel an install follows (doc 49 section 6). An install is on one channel at a time. The channel set is
/// LTSC, Stable, Beta and Nightly (owner decision, 2026-11-30). The old <c>lts</c> value is still read as LTSC, so older
/// settings keep working; Alpha and Latest-Commit are not accepted.
/// </summary>
public enum UpdateChannel
{
    Stable,
    Beta,
    Nightly,
    Ltsc,
}

/// <summary>Setting-value mapping for <see cref="UpdateChannel"/>.</summary>
public static class UpdateChannels
{
    /// <summary>The channel an install follows until the operator or user picks another (doc 49: the production default).</summary>
    public const UpdateChannel Default = UpdateChannel.Stable;

    /// <summary>The setting value: <c>ltsc</c>, <c>stable</c>, <c>beta</c> or <c>nightly</c>.</summary>
    public static string ToSettingValue(UpdateChannel channel) => channel switch
    {
        UpdateChannel.Stable => "stable",
        UpdateChannel.Beta => "beta",
        UpdateChannel.Nightly => "nightly",
        UpdateChannel.Ltsc => "ltsc",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown update channel."),
    };

    /// <summary>Parses a setting value, ignoring case and surrounding space. Unknown values (including <c>alpha</c>) fail.</summary>
    public static bool TryParse(string? value, out UpdateChannel channel)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "stable":
                channel = UpdateChannel.Stable;
                return true;
            case "beta":
                channel = UpdateChannel.Beta;
                return true;
            case "nightly":
                channel = UpdateChannel.Nightly;
                return true;
            case "ltsc":
            case "lts":
                channel = UpdateChannel.Ltsc;
                return true;
            default:
                channel = Default;
                return false;
        }
    }
}
