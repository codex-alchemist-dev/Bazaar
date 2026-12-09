using System.Collections.Immutable;
using System.Globalization;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// Operator settings for the broker (doc 48 section 10). Lease lifetime is short, and the upper bound has a floor: the settings may only
/// tighten. A value above the shipped ceiling is clamped to it and the clamp is audited. The shipped defaults are defaults of an OPEN item
/// (doc 48 section 10, "default lease lifetime and rotation schedule per class"), not decisions.
/// </summary>
public sealed record CredentialBrokerOptions
{
    /// <summary>The configuration section.</summary>
    public const string ConfigurationSection = "Bazaar:CredentialBroker";

    /// <summary>Hard ceiling in minutes. <see cref="MaxLeaseMinutes"/> above it is clamped to it. A setting may only tighten this.</summary>
    public const int ShippedMaxLeaseMinutesCeiling = 60;

    /// <summary>Shipped default lease lifetime in minutes (OPEN default).</summary>
    public const int ShippedDefaultLeaseMinutes = 5;

    /// <summary>Shipped default ceiling in minutes (OPEN default).</summary>
    public const int ShippedMaxLeaseMinutes = 15;

    /// <summary>Hard ceiling on a rotation interval, in hours (one year). A longer setting is clamped.</summary>
    public const int ShippedRotationIntervalCeilingHours = 8760;

    /// <summary>Shipped rotation interval for a class with no setting, in hours (30 days, OPEN default).</summary>
    public const int ShippedRotationIntervalHours = 720;

    /// <summary><c>Bazaar:CredentialBroker:DefaultLeaseMinutes</c>.</summary>
    public int DefaultLeaseMinutes { get; init; } = ShippedDefaultLeaseMinutes;

    /// <summary><c>Bazaar:CredentialBroker:MaxLeaseMinutes</c>. Above <see cref="ShippedMaxLeaseMinutesCeiling"/> it is clamped.</summary>
    public int MaxLeaseMinutes { get; init; } = ShippedMaxLeaseMinutes;

    /// <summary><c>Bazaar:CredentialBroker:Rotation:&lt;class&gt;:IntervalHours</c>, by class name.</summary>
    public ImmutableDictionary<string, int> RotationIntervalHours { get; init; } = ImmutableDictionary<string, int>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    /// <summary>The effective lease limits, after the floor.</summary>
    public BrokerLimits Limits
    {
        get
        {
            var max = Math.Clamp(MaxLeaseMinutes, 1, ShippedMaxLeaseMinutesCeiling);
            var def = Math.Clamp(DefaultLeaseMinutes, 1, max);
            return new BrokerLimits(TimeSpan.FromMinutes(def), TimeSpan.FromMinutes(max));
        }
    }

    /// <summary>The effective rotation interval for a class.</summary>
    public TimeSpan IntervalFor(string secretClass) =>
        TimeSpan.FromHours(Math.Clamp(
            RotationIntervalHours.TryGetValue(secretClass, out var hours) ? hours : ShippedRotationIntervalHours,
            1,
            ShippedRotationIntervalCeilingHours));

    /// <summary>Settings that were outside what the floor allows and were clamped. Written to the audit log by the broker on first use.</summary>
    public IReadOnlyList<string> Clamps
    {
        get
        {
            var list = new List<string>();
            if (MaxLeaseMinutes > ShippedMaxLeaseMinutesCeiling)
            {
                list.Add(string.Create(CultureInfo.InvariantCulture, $"MaxLeaseMinutes {MaxLeaseMinutes} above the floor ceiling {ShippedMaxLeaseMinutesCeiling}, clamped"));
            }

            if (MaxLeaseMinutes < 1 || DefaultLeaseMinutes < 1)
            {
                list.Add("lease minutes below 1, clamped to 1");
            }

            if (DefaultLeaseMinutes > Limits.MaxLease.TotalMinutes)
            {
                list.Add(string.Create(CultureInfo.InvariantCulture, $"DefaultLeaseMinutes {DefaultLeaseMinutes} above the effective maximum, clamped"));
            }

            foreach (var (name, hours) in RotationIntervalHours)
            {
                if (hours > ShippedRotationIntervalCeilingHours || hours < 1)
                {
                    list.Add(string.Create(CultureInfo.InvariantCulture, $"Rotation:{name}:IntervalHours {hours} outside 1..{ShippedRotationIntervalCeilingHours}, clamped"));
                }
            }

            return list;
        }
    }
}
