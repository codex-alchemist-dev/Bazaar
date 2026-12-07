namespace Bazaar.ModuleRebuild;

/// <summary>One queued rebuild: the build id and the module ids the owner's committed selection turns on.</summary>
public sealed record RebuildRequest(string BuildId, long SelectionRevision, IReadOnlyList<string> SelectedModuleIds);

/// <summary>A server build made for one module set: the files the new runtime slot will hold.</summary>
public sealed record ServerBuildArtifact(string Version, string BuildId, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Files);

/// <summary>The outcome of putting a build into the inactive A/B slot. <see cref="Promoted"/> is true only after the swap survived probation.</summary>
public sealed record ServerApplyResult(bool Promoted, string Outcome, string? Reason);

/// <summary>The outcome of rebuilding the clients without the removed modules.</summary>
public sealed record ClientRebuildResult(bool Succeeded, string Summary);

/// <summary>The rebuild jobs as the runner sees them. The company build module's Postgres queue implements it.</summary>
public interface IRebuildSource
{
    /// <summary>Moves the oldest queued job to running and returns it, or null when none is queued.</summary>
    Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default);

    /// <summary>Ends a running job. False when it was not running.</summary>
    Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default);

    /// <summary>Puts a running job back to queued with a status note, so it runs again later. False when the source cannot, and the caller then ends the job as failed.</summary>
    Task<bool> ReleaseAsync(string buildId, string? summary, CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>Renews the claim on a running job, so a long build is not taken for a dead host. False when the job is no longer this host's (reclaimed or ended): the caller stops its work. A source without leases always answers true.</summary>
    Task<bool> HeartbeatAsync(string buildId, CancellationToken ct = default) => Task.FromResult(true);
}

/// <summary>Builds the server with a given module set (distribution.json narrowed to the selection) and returns its files.</summary>
public interface IServerBuildProducer
{
    /// <summary>Builds the server. The result carries the module set as <c>installed-modules.json</c> so the new slot starts with it.</summary>
    Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default);
}

/// <summary>
/// Stages a build into the inactive Kodo slot, signs it, swaps the pointer and runs probation (doc 46 sections 6.3 and 7.8). The signing key
/// and its custody sit behind this port and are a setting; with no signer configured an implementation must fail closed.
/// </summary>
public interface IServerSlotApply
{
    /// <summary>Applies the build. Never throws for a refused or failed apply; it returns the outcome.</summary>
    Task<ServerApplyResult> ApplyAsync(ServerBuildArtifact build, CancellationToken ct = default);
}

/// <summary>Rebuilds the clients without the modules the selection removed and publishes them to the in-place client update feed (doc 37 section 4a).</summary>
public interface IClientRebuild
{
    /// <summary>Rebuilds and publishes. Never throws for a failed build; it returns the outcome.</summary>
    Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default);
}

/// <summary>The owner's answer to the signing approval for one rebuild.</summary>
public enum RebuildApproval
{
    /// <summary>The owner has not decided yet, or the ask could not be filed. Nothing runs.</summary>
    Pending,

    /// <summary>The owner approved with a device-signed decision. It is spent by this answer.</summary>
    Approved,

    /// <summary>The owner denied it, or it expired. Nothing runs.</summary>
    Denied,
}

/// <summary>
/// The owner's approval for the signatures one rebuild makes (BAZAAR-COMPONENTS section 3, custody option A). One approval covers every
/// signature inside one rebuild job, so the owner is asked once and not once per archive.
/// </summary>
public interface IRebuildSigningApproval
{
    /// <summary>Files or finds the approval for this rebuild's selection and answers it. Never throws for a refusal.</summary>
    Task<RebuildApproval> RequestAsync(RebuildRequest request, CancellationToken ct = default);
}
