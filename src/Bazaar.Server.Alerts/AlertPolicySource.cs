namespace Bazaar.Server.Alerts;

/// <summary>
/// The reminder policy per tier and the notification recipients, as one immutable snapshot that a refresh swaps whole
/// (docs/design/96 sections 6 and 11). Readers never block and never see half a refresh. Until the first refresh, or without a
/// settings store, the shipped defaults apply. The lifecycle and the notification sink read it.
/// </summary>
public sealed class AlertPolicySource(AlertTierRegistry tiers) : IAlertPolicyProvider
{
    private volatile Snapshot _snapshot = Snapshot.Empty;

    /// <inheritdoc />
    public AlertTierPolicy PolicyFor(string tierKey)
    {
        ArgumentNullException.ThrowIfNull(tierKey);
        return _snapshot.Policies.TryGetValue(tierKey, out var policy)
            ? policy
            : WithTopFloor(tierKey, AlertDefaultPolicies.For(tierKey, tiers), tiers);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> RecipientsFor(string channelId)
    {
        ArgumentNullException.ThrowIfNull(channelId);
        return _snapshot.Recipients.TryGetValue(channelId, out var list) ? list : [];
    }

    /// <summary>Swaps in a new snapshot.</summary>
    internal void Apply(IReadOnlyDictionary<string, AlertTierPolicy> policies, IReadOnlyDictionary<string, IReadOnlyList<string>> recipients) =>
        _snapshot = new Snapshot(policies, recipients);

    /// <summary>
    /// Builds one tier's policy from its setting values (a null value is the shipped default). The acknowledged-state rules are the
    /// shipped ones: doc 96 lists no key for them. <paramref name="yellowEscalateToRedHours"/> applies to the tier named
    /// <c>yellow</c> only and raises it to the top tier.
    /// </summary>
    public static AlertTierPolicy Build(
        string tierKey,
        AlertTierRegistry tiers,
        int? intervalMin,
        int? reminderMax,
        IReadOnlyList<string>? channels,
        int? escalationMin,
        int yellowEscalateToRedHours)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        var policy = AlertDefaultPolicies.For(tierKey, tiers);
        if (intervalMin is { } interval)
        {
            policy = policy with { OpenInterval = interval > 0 ? TimeSpan.FromMinutes(interval) : null };
        }

        if (reminderMax is { } max)
        {
            policy = policy with { OpenMax = max };
        }

        if (channels is not null)
        {
            policy = policy with { Channels = channels };
        }

        if (escalationMin is { } escalation)
        {
            policy = policy with { ChainEscalateAfter = escalation > 0 ? TimeSpan.FromMinutes(escalation) : null };
        }

        if (string.Equals(tierKey, "yellow", StringComparison.Ordinal) && yellowEscalateToRedHours > 0 && !tiers.IsTop(tierKey))
        {
            policy = policy with { EscalateAfter = TimeSpan.FromHours(yellowEscalateToRedHours), EscalateToTierKey = tiers.Top.Key };
        }

        return WithTopFloor(tierKey, policy, tiers);
    }

    /// <summary>Floor, not a setting: the top tier always reminds, and no quiet window holds it back.</summary>
    private static AlertTierPolicy WithTopFloor(string tierKey, AlertTierPolicy policy, AlertTierRegistry tiers)
    {
        if (!tiers.IsTop(tierKey))
        {
            return policy;
        }

        var shipped = AlertDefaultPolicies.For(tierKey, tiers);
        return policy with { OpenInterval = policy.OpenInterval ?? shipped.OpenInterval, QuietApplies = false };
    }

    private sealed record Snapshot(IReadOnlyDictionary<string, AlertTierPolicy> Policies, IReadOnlyDictionary<string, IReadOnlyList<string>> Recipients)
    {
        public static Snapshot Empty { get; } = new(new Dictionary<string, AlertTierPolicy>(), new Dictionary<string, IReadOnlyList<string>>());
    }
}
