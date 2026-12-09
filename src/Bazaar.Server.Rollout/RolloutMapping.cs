using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Modules.Releases;
using Cdax.Kodo.Rings;
using KodoChannel = Cdax.Kodo.Rings.ReleaseChannel;
using KodoRing = Cdax.Kodo.Rings.ReleaseRing;
using ReleaseChannel = Bazaar.Server.Modules.Releases.ReleaseChannel;
using ReleaseRing = Bazaar.Server.Modules.Releases.ReleaseRing;

namespace Bazaar.Server.Rollout;

/// <summary>
/// Words, enum mappings and JSON for the rollout record. Doc 49 owns the channels and rings (<see cref="ReleaseChannel"/>, <see cref="ReleaseRing"/> in
/// <c>Bazaar.Server.Modules.Releases</c>); Kodo's ring core (<c>Cdax.Kodo.Rings</c>, doc 46 section 16.11) has its own enums with the same members, mapped here.
/// </summary>
internal static class RolloutMapping
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static string Word(ReleaseChannel channel) => channel switch
    {
        ReleaseChannel.Stable => "stable",
        ReleaseChannel.Beta => "beta",
        ReleaseChannel.Nightly => "nightly",
        ReleaseChannel.Ltsc => "ltsc",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown channel."),
    };

    internal static bool TryChannel(string? word, out ReleaseChannel channel)
    {
        (bool ok, ReleaseChannel value) = word switch
        {
            "stable" => (true, ReleaseChannel.Stable),
            "beta" => (true, ReleaseChannel.Beta),
            "nightly" => (true, ReleaseChannel.Nightly),
            "ltsc" => (true, ReleaseChannel.Ltsc),
            _ => (false, default),
        };
        channel = value;
        return ok;
    }

    internal static KodoChannel ToKodo(ReleaseChannel channel) => channel switch
    {
        ReleaseChannel.Stable => KodoChannel.Stable,
        ReleaseChannel.Beta => KodoChannel.Beta,
        ReleaseChannel.Nightly => KodoChannel.Nightly,
        ReleaseChannel.Ltsc => KodoChannel.Lts,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown channel."),
    };

    internal static string Word(ReleaseRing ring) => ring switch
    {
        ReleaseRing.Canary => "canary",
        ReleaseRing.Early => "early",
        ReleaseRing.Broad => "broad",
        _ => throw new ArgumentOutOfRangeException(nameof(ring), ring, "Unknown ring."),
    };

    internal static bool TryRing(string? word, out ReleaseRing ring)
    {
        (bool ok, ReleaseRing value) = word switch
        {
            "canary" => (true, ReleaseRing.Canary),
            "early" => (true, ReleaseRing.Early),
            "broad" => (true, ReleaseRing.Broad),
            _ => (false, default),
        };
        ring = value;
        return ok;
    }

    internal static KodoRing ToKodo(ReleaseRing ring) => ring switch
    {
        ReleaseRing.Canary => KodoRing.Canary,
        ReleaseRing.Early => KodoRing.Early,
        ReleaseRing.Broad => KodoRing.Broad,
        _ => throw new ArgumentOutOfRangeException(nameof(ring), ring, "Unknown ring."),
    };

    internal static ReleaseRing FromKodo(KodoRing ring) => ring switch
    {
        KodoRing.Canary => ReleaseRing.Canary,
        KodoRing.Early => ReleaseRing.Early,
        KodoRing.Broad => ReleaseRing.Broad,
        _ => throw new ArgumentOutOfRangeException(nameof(ring), ring, "Unknown ring."),
    };

    internal static string Word(ReleaseCandidateStatus status) => status switch
    {
        ReleaseCandidateStatus.Candidate => RolloutStatuses.Candidate,
        ReleaseCandidateStatus.Rolling => RolloutStatuses.Rolling,
        ReleaseCandidateStatus.Halted => RolloutStatuses.Halted,
        ReleaseCandidateStatus.Complete => RolloutStatuses.Complete,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown status."),
    };

    /// <summary>The candidate a record describes, or null when a word in it is not one the driver writes (a corrupt or foreign row).</summary>
    internal static ReleaseCandidate? ToCandidate(RolloutRecord record)
    {
        if (!TryChannel(record.Channel, out ReleaseChannel channel) || !TryRing(record.Ring, out ReleaseRing ring))
        {
            return null;
        }

        ReleaseCandidateStatus? status = record.Status switch
        {
            RolloutStatuses.Candidate => ReleaseCandidateStatus.Candidate,
            RolloutStatuses.Rolling => ReleaseCandidateStatus.Rolling,
            RolloutStatuses.Halted => ReleaseCandidateStatus.Halted,
            RolloutStatuses.Complete => ReleaseCandidateStatus.Complete,
            _ => null,
        };
        return status is { } s ? new ReleaseCandidate(record.Version, channel, ring, s, record.StatusChangedAt, record.HaltReason) : null;
    }

    internal static RolloutRecord WithCandidate(RolloutRecord record, ReleaseCandidate candidate) =>
        record with
        {
            Ring = Word(candidate.Ring),
            Status = Word(candidate.Status),
            StatusChangedAt = candidate.StatusChangedAt,
            HaltReason = candidate.HaltReason,
        };

    internal static string ToJson(ReleaseRollout rollout) => JsonSerializer.Serialize(rollout, Json);

    internal static string ToJson(RingHaltDecision decision) => JsonSerializer.Serialize(decision, Json);

    internal static ReleaseRollout? ParseRollout(string json)
    {
        try
        {
            ReleaseRollout? rollout = JsonSerializer.Deserialize<ReleaseRollout>(json, Json);
            return rollout is { Rings.Count: 3 } && rollout.Rings.Select((r, i) => (int)r.Ring == i).All(x => x) ? rollout : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static RingHaltDecision? ParseDecision(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RingHaltDecision>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The live ring of a rollout, or null.</summary>
    internal static RingProgress? LiveRing(ReleaseRollout rollout) => rollout.Rings.FirstOrDefault(r => r.Status == RingStatus.Live);

    /// <summary>The halted ring of a rollout, or null.</summary>
    internal static RingProgress? HaltedRing(ReleaseRollout rollout) => rollout.Rings.FirstOrDefault(r => r.Status == RingStatus.Halted);

    /// <summary>Maps a collector report to the Kodo cohort. Failed migrations and signature checks count as failed self-checks (doc 49 section 6).</summary>
    internal static CohortSignals ToCohort(RolloutCohortReport report, string releaseId, KodoRing ring) =>
        new(
            releaseId,
            ring,
            report.WindowStart,
            report.WindowEnd,
            report.Devices,
            report.Sessions,
            report.Crashes,
            report.ErrorEvents,
            report.StreamAttempts,
            report.StreamFailures,
            [.. report.ContractFailures.Select(f => new ContractFailure(f.ModuleId, f.Code, f.Critical))],
            report.SloBurnRate,
            report.SelfTestsRun + Math.Max(report.FailedMigrations, 0) + Math.Max(report.FailedSignatureChecks, 0),
            report.SelfTestsFailed + Math.Max(report.FailedMigrations, 0) + Math.Max(report.FailedSignatureChecks, 0),
            [.. report.RedCriticalProbes]);
}
