using Cdax.Kodo.Responder;
using Cdax.Kodo.Settings;

namespace Bazaar.Server.Kodo;

/// <summary>Builds the Responder's <see cref="AlertOptions"/> for this install (doc 46 sections 16.1 and 20).</summary>
public static class KodoAlertRouting
{
    /// <summary>
    /// The shipped options with the operator's escalation window (<c>kodo.alert.escalation_min.critical</c>) and the channel table cut to
    /// the channels that exist. <see cref="AlertChannelKind.InClient"/> is always kept: the router refuses a critical route without it.
    /// </summary>
    public static AlertOptions OptionsFor(KodoServerOptions options, IEnumerable<AlertChannelKind> registered)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registered);
        HashSet<AlertChannelKind> have = [.. registered, AlertChannelKind.InClient];
        Dictionary<AlertSeverity, IReadOnlyList<AlertChannelKind>> channels = [];
        foreach ((AlertSeverity severity, IReadOnlyList<AlertChannelKind> kinds) in AlertOptions.DefaultChannels)
        {
            channels[severity] = [.. kinds.Where(have.Contains)];
        }

        return new AlertOptions
        {
            CriticalEscalation = TimeSpan.FromMinutes(options.Settings.GetInt(KodoSettingKey.AlertEscalationCriticalMinutes)),
            Channels = channels,
        };
    }
}
