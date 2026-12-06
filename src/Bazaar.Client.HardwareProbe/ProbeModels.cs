using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe;

/// <summary>How far a claim is trusted (docs/design/74 section 5.1). The highest confidence wins a merge outright; claims are never averaged.</summary>
public enum ClaimConfidence
{
    Imported = 0,
    Heuristic = 1,
    Reported = 2,
    Authoritative = 3,
}

/// <summary>One fact about one device from one client provider. <paramref name="Kind"/> is a lower-case facet kind (cpu, memory, gpu, npu, thermal, power and so on).</summary>
public sealed record FacetClaim(string Kind, string DeviceKey, string Attribute, string Value, string Source, ClaimConfidence Confidence);

/// <summary>A probe note, a code only (doc 74 section 5.1), for example <c>claim.conflict</c>.</summary>
public sealed record ProbeNote(string Code);

/// <summary>What one provider found. A provider that does not apply returns no claims and no notes.</summary>
public sealed record FacetResult(IReadOnlyList<FacetClaim> Claims, IReadOnlyList<ProbeNote> Notes)
{
    public static FacetResult None { get; } = new([], []);
}

/// <summary>
/// A client-side facet provider (docs/design/74 section 5.6). Windows and Linux heads add their own small providers; whether they can share
/// the server provider code is OPEN (doc 74 question 6), so none is referenced here. A provider never sends content and never throws for a
/// missing tool: it returns no claims and a note.
/// </summary>
public interface IClientFacetProvider
{
    string ProviderId { get; }

    Task<FacetResult> ProbeAsync(CancellationToken cancellationToken);
}

/// <summary>Sends the profile to the server over the authenticated connection and returns the server's tier answer, or null when it could not.</summary>
public interface IHardwareProfileUploader
{
    Task<TierReport?> UploadAsync(HardwareProfileDto profile, CancellationToken cancellationToken);
}

/// <summary>What was cached last: the tier report and the stamp of the app and driver state it was probed under.</summary>
public sealed record CachedTier(TierReport Report, DateTimeOffset ReceivedAt, string ProbeStamp);

/// <summary>Keeps the last tier report on this device, so a cold start with no connection still has a tier.</summary>
public interface ITierCache
{
    CachedTier? Load();

    void Save(CachedTier cached);
}
