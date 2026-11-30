namespace Bazaar.Server.Alerts;

/// <summary>The shipped reminder policy per tier (docs/design/96 section 6). Tiers the operator adds start from the policy of the nearest lower shipped tier.</summary>
public static class AlertDefaultPolicies
{
    /// <summary>Reserved channel token: the Alerts pane and start-screen tile. Not a registry channel.</summary>
    public const string InClient = AlertPolicySettings.InClientChannel;

    /// <summary>Reserved channel token: the GC line (docs/design/96 section 7). Not a registry channel.</summary>
    public const string Gc = AlertPolicySettings.GcChannel;

    /// <summary>Doc 96 section 11 default for <c>alerts.policy.&lt;tier&gt;.channels</c>: green in-client; yellow in-client and gc; red in-client, gc, push, email.</summary>
    public static IReadOnlyList<string> DefaultChannels(bool top, bool lowest) =>
        top ? [InClient, Gc, "push", "email"] : lowest ? [InClient] : [InClient, Gc];

    public static AlertTierPolicy For(string tierKey, AlertTierRegistry tiers)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        if (tiers.IsTop(tierKey))
        {
            return new(TimeSpan.FromMinutes(15), 8, TimeSpan.FromHours(1), TimeSpan.FromHours(4), null, null, null, false, DefaultChannels(true, false), TimeSpan.FromMinutes(15));
        }

        return tierKey switch
        {
            "green" => new(null, 0, null, null, null, null, null, true, DefaultChannels(false, true)),
            _ => new(TimeSpan.FromHours(4), 6, null, TimeSpan.FromDays(1), 3, null, null, true, DefaultChannels(false, false)),
        };
    }
}
