namespace Bazaar.Server.Alerts;

/// <summary>The shipped reminder policy per tier (docs/design/96 section 6). Tiers the operator adds start from the policy of the nearest lower shipped tier.</summary>
public static class AlertDefaultPolicies
{
    public static AlertTierPolicy For(string tierKey, AlertTierRegistry tiers)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        if (tiers.IsTop(tierKey))
        {
            return new(TimeSpan.FromMinutes(15), 8, TimeSpan.FromHours(1), TimeSpan.FromHours(4), null, null, null, false);
        }

        return tierKey switch
        {
            "green" => new(null, 0, null, null, null, null, null, true),
            _ => new(TimeSpan.FromHours(4), 6, null, TimeSpan.FromDays(1), 3, null, null, true),
        };
    }
}
