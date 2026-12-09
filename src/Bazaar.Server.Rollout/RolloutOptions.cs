using ReleaseChannel = Bazaar.Server.Modules.Releases.ReleaseChannel;
using ReleaseRing = Bazaar.Server.Modules.Releases.ReleaseRing;
using Bazaar.Server.Modules.Releases;
using Cdax.Kodo.Rings;
using Microsoft.Extensions.Configuration;
using KodoChannel = Cdax.Kodo.Rings.ReleaseChannel;

namespace Bazaar.Server.Rollout;

/// <summary>
/// Operator settings of the rollout driver (doc 49 section 6, PLANNED thresholds; DECISIONS-LOG round 13). Section <c>Bazaar:Rollout</c>.
/// Every value has a safe shipped default. A setting may tighten a threshold, never loosen it below the floors Kodo enforces
/// (<see cref="RingHaltOptions.Validate"/>), and the gate cannot be disabled for the broad ring of the stable channel. A bad value throws at start.
/// </summary>
public sealed record RolloutOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Bazaar:Rollout";

    /// <summary>Shortest and longest evaluation interval a setting may take.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);

    /// <summary>The longest evaluation interval a setting may take.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromHours(1);

    /// <summary>How often the evaluation job runs. Default 5 minutes.</summary>
    public TimeSpan EvaluationInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Percent of installs in the canary ring (1 to 10), counted with <see cref="RingBucket"/>. Default 3 (doc 46 section 16.11: canary 3 percent).
    /// </summary>
    public int CanaryPercent { get; init; } = 3;

    /// <summary>
    /// Percent of installs inside the early ring, canary included (canary percent up to 60). Ring membership is nested, so this is the share that
    /// can see the build while it is in the early ring. Default 28 (canary 3 plus early 25, doc 46 section 16.11).
    /// </summary>
    public int EarlyPercent { get; init; } = 28;

    /// <summary>Installs the owner picked for the canary ring. They are offered a rolling build from the canary ring on (doc 49 section 6).</summary>
    public IReadOnlySet<string> CanaryInstalls { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Installs that opted in to the early ring. They are offered a rolling build once it reaches early.</summary>
    public IReadOnlySet<string> EarlyInstalls { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>When true, a build with no release record is not offered. Default false, so feeds that never proposed a build keep working.</summary>
    public bool RequireRecord { get; init; }

    /// <summary>
    /// Gates the operator switched off, as <c>channel:ring</c> words (for example <c>nightly:early</c>). A disabled gate skips cohort evaluation and
    /// clears the ring after its probation. <c>stable:broad</c> is refused (doc 49 section 6 floor).
    /// </summary>
    public IReadOnlySet<string> DisabledGates { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Halt thresholds and probation per channel. Start from the shipped profiles; a setting may only tighten them.</summary>
    public IReadOnlyDictionary<KodoChannel, RingChannelProfile> Profiles { get; init; } = RingChannelProfile.Defaults;

    /// <summary>True when the health gate runs for the ring of the channel.</summary>
    public bool IsGateEnabled(ReleaseChannel channel, ReleaseRing ring) =>
        !DisabledGates.Contains(RolloutMapping.Word(channel) + ":" + RolloutMapping.Word(ring));

    /// <summary>The percent of installs inside a ring (canary percent, early percent, 100 for broad).</summary>
    public int PercentFor(ReleaseRing ring) => ring switch
    {
        ReleaseRing.Canary => CanaryPercent,
        ReleaseRing.Early => EarlyPercent,
        _ => 100,
    };

    /// <summary>Checks every value. A bad or loosening value throws.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(EvaluationInterval, MinInterval);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EvaluationInterval, MaxInterval);
        ArgumentOutOfRangeException.ThrowIfLessThan(CanaryPercent, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CanaryPercent, 10);
        ArgumentOutOfRangeException.ThrowIfLessThan(EarlyPercent, CanaryPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EarlyPercent, 60);
        foreach (string gate in DisabledGates)
        {
            string[] parts = gate.Split(':');
            if (parts.Length != 2 || !RolloutMapping.TryChannel(parts[0], out _) || !RolloutMapping.TryRing(parts[1], out _))
            {
                throw new ArgumentException($"Disabled gate '{gate}' is not channel:ring.", nameof(DisabledGates));
            }
        }

        if (DisabledGates.Contains("stable:broad"))
        {
            throw new ArgumentException("The gate cannot be disabled for the broad ring of the stable channel (doc 49 section 6).", nameof(DisabledGates));
        }

        foreach (KodoChannel channel in Enum.GetValues<KodoChannel>())
        {
            if (!Profiles.TryGetValue(channel, out RingChannelProfile? profile))
            {
                throw new ArgumentException($"No profile for channel {channel}.", nameof(Profiles));
            }

            profile.Validate();
        }
    }

    /// <summary>
    /// Reads the section. Keys: <c>EvaluationIntervalSeconds</c>, <c>CanaryPercent</c>, <c>EarlyPercent</c>, <c>CanaryInstalls</c> and
    /// <c>EarlyInstalls</c> (comma lists), <c>RequireRecord</c>, <c>DisabledGates</c> (comma list), and per channel
    /// <c>Channels:&lt;Stable|Beta|Nightly|Ltsc&gt;:</c> <c>ProbationHours</c>, <c>CrashMultiple</c>, <c>CrashMinEvents</c>, <c>ErrorMultiple</c>,
    /// <c>ErrorMinEvents</c>, <c>StreamMultiple</c>, <c>StreamMinEvents</c>, <c>SloBurnHalt</c>, <c>ObservationMinutes</c>, <c>MinDevices</c>, <c>MinSessions</c>.
    /// A value that does not parse, or that loosens a floor, throws.
    /// </summary>
    public static RolloutOptions Read(IConfiguration? section)
    {
        RolloutOptions options = new();
        if (section is null)
        {
            return options;
        }

        options = options with
        {
            EvaluationInterval = Int(section, "EvaluationIntervalSeconds") is { } secs ? TimeSpan.FromSeconds(secs) : options.EvaluationInterval,
            CanaryPercent = Int(section, "CanaryPercent") ?? options.CanaryPercent,
            EarlyPercent = Int(section, "EarlyPercent") ?? options.EarlyPercent,
            RequireRecord = Bool(section, "RequireRecord") ?? options.RequireRecord,
            CanaryInstalls = List(section, "CanaryInstalls") ?? options.CanaryInstalls,
            EarlyInstalls = List(section, "EarlyInstalls") ?? options.EarlyInstalls,
            DisabledGates = List(section, "DisabledGates") ?? options.DisabledGates,
        };

        Dictionary<KodoChannel, RingChannelProfile> profiles = new(RingChannelProfile.Defaults);
        foreach ((string key, KodoChannel channel) in new[]
        {
            ("Stable", KodoChannel.Stable), ("Beta", KodoChannel.Beta), ("Nightly", KodoChannel.Nightly), ("Ltsc", KodoChannel.Lts),
        })
        {
            IConfigurationSection node = section.GetSection("Channels:" + key);
            if (!node.GetChildren().Any())
            {
                continue;
            }

            RingChannelProfile profile = profiles[channel];
            RingHaltOptions halt = profile.Halt with
            {
                CrashMultiple = Dec(node, "CrashMultiple") ?? profile.Halt.CrashMultiple,
                CrashMinEvents = Int(node, "CrashMinEvents") ?? profile.Halt.CrashMinEvents,
                ErrorMultiple = Dec(node, "ErrorMultiple") ?? profile.Halt.ErrorMultiple,
                ErrorMinEvents = Int(node, "ErrorMinEvents") ?? profile.Halt.ErrorMinEvents,
                StreamMultiple = Dec(node, "StreamMultiple") ?? profile.Halt.StreamMultiple,
                StreamMinEvents = Int(node, "StreamMinEvents") ?? profile.Halt.StreamMinEvents,
                SloBurnHalt = Dec(node, "SloBurnHalt") ?? profile.Halt.SloBurnHalt,
                ObservationWindow = Int(node, "ObservationMinutes") is { } minutes ? TimeSpan.FromMinutes(minutes) : profile.Halt.ObservationWindow,
                MinDevices = Int(node, "MinDevices") ?? profile.Halt.MinDevices,
                MinSessions = Int(node, "MinSessions") ?? profile.Halt.MinSessions,
            };
            profiles[channel] = profile with
            {
                Halt = halt,
                Probation = Int(node, "ProbationHours") is { } hours ? TimeSpan.FromHours(hours) : profile.Probation,
            };
        }

        options = options with { Profiles = profiles };
        options.Validate();
        return options;
    }

    private static int? Int(IConfiguration c, string key) =>
        c[key] is { Length: > 0 } v ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static decimal? Dec(IConfiguration c, string key) =>
        c[key] is { Length: > 0 } v ? decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static bool? Bool(IConfiguration c, string key) => c[key] is { Length: > 0 } v ? bool.Parse(v) : null;

    private static HashSet<string>? List(IConfiguration c, string key) =>
        c[key] is { } v ? new HashSet<string>(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal) : null;
}
