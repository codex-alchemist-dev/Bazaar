using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Skills;

/// <summary>What registering a skill folder did.</summary>
public enum SkillRegisterOutcome
{
    /// <summary>A new version was added in quarantine.</summary>
    Added,

    /// <summary>The folder's digest is already known. Nothing changed.</summary>
    Unchanged,

    /// <summary>No such folder, or no <c>SKILL.md</c> in it.</summary>
    NotFound,

    /// <summary>The name is not a valid skill name.</summary>
    BadName,

    /// <summary>A size ceiling is broken. The reason is in <see cref="SkillRegisterResult.Reason"/>.</summary>
    TooLarge,

    /// <summary>The module is switched off.</summary>
    Disabled,
}

/// <summary>The result of registering a skill folder.</summary>
public sealed record SkillRegisterResult(SkillRegisterOutcome Outcome, string? Digest = null, string? Reason = null);

/// <summary>What a state change did.</summary>
public enum SkillActionOutcome
{
    /// <summary>The state changed.</summary>
    Done,

    /// <summary>No such version.</summary>
    NotFound,

    /// <summary>The version is not in a state this action may start from.</summary>
    WrongState,

    /// <summary>An agent-authored version and <c>skills.allow_agent_authored</c> is off.</summary>
    AgentAuthoredNotAllowed,

    /// <summary>The signed payload does not cover this name and digest.</summary>
    PayloadMismatch,

    /// <summary>The signature, key, expiry or nonce failed. No detail is given.</summary>
    SignatureRefused,
}

/// <summary>Why <see cref="SkillService.LoadAsync"/> did or did not return text.</summary>
public enum SkillLoadOutcome
{
    /// <summary>The text is returned.</summary>
    Loaded,

    /// <summary>The module is off.</summary>
    Disabled,

    /// <summary>The agent has no grant for the name (or the name does not exist).</summary>
    NotGranted,

    /// <summary>No approved version, or no files in the Vault.</summary>
    NotApproved,

    /// <summary>The Vault files no longer hash to the approved digest. Fails closed.</summary>
    DigestMismatch,

    /// <summary>The Vault files break a size ceiling.</summary>
    TooLarge,
}

/// <summary>A loaded skill: the text and how to treat it.</summary>
public sealed record SkillLoadResult(SkillLoadOutcome Outcome, string? Text = null, string? Digest = null, SkillSourceTrust? Trust = null);

/// <summary>Why <see cref="SkillService.ReadVersionFilesAsync"/> did or did not return files (doc 99 section 3.8, PROPOSED).</summary>
public enum SkillFilesOutcome
{
    /// <summary>The Vault files hash to the requested digest; they are returned.</summary>
    Found,

    /// <summary>The module is off.</summary>
    Disabled,

    /// <summary>No such version, or the folder is gone.</summary>
    NotFound,

    /// <summary>The Vault files no longer hash to the requested digest (a superseded version, or files edited since registration). No text is served.</summary>
    TextChanged,

    /// <summary>The Vault files break a size ceiling. No text is served.</summary>
    TooLarge,
}

/// <summary>The files of one version for the owner's review view, served only when they hash to the version's digest.</summary>
public sealed record SkillFilesResult(SkillFilesOutcome Outcome, SkillVersion? Version = null, IReadOnlyList<SkillFile>? Files = null);

/// <summary>One line of an agent's skill index.</summary>
public sealed record SkillIndexEntry(string Name, string Description);

/// <summary>
/// The skills module's rules (docs/design/99-skills-module.md sections 3.2, 3.3, 3.7). A skill is text: nothing here runs a file, grants a
/// tool or contacts an agent. A version is approved only by an owner-signed payload through <see cref="IOwnerSignatureVerifier"/> bound to its digest.
/// </summary>
public sealed partial class SkillService(
    ISkillStore store,
    ISkillFileSource files,
    IOwnerSignatureVerifier verifier,
    ISkillSettings settings,
    TimeProvider time,
    ILogger<SkillService>? logger = null)
{
    /// <summary>The owner-signed action name (doc 99 section 3.7, PROPOSED).</summary>
    public const string ApproveAction = "skills.approve";

    private readonly ILogger _log = logger ?? NullLogger<SkillService>.Instance;
    private readonly List<string> _integrityWarnings = [];
    private readonly object _warningLock = new();

    /// <summary>The args hash the owner's device must sign: SHA-256 of <c>skill:&lt;name&gt;</c>, a newline and the digest.</summary>
    public static byte[] ArgsHashFor(string name, string digest) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("skill:" + name + "\n" + digest));

    /// <summary>Skill names whose Vault files failed the digest check at load. Cleared when the skill loads cleanly again. Feeds the module's health warning.</summary>
    public IReadOnlyList<string> IntegrityWarnings
    {
        get
        {
            lock (_warningLock)
            {
                return [.. _integrityWarnings];
            }
        }
    }

    /// <summary>Reads the skill folder from the Vault and records its digest as a new quarantined version. A changed digest revokes the earlier approval.</summary>
    public async Task<SkillRegisterResult> RegisterAsync(string name, SkillSourceTrust trust, string actor, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct).ConfigureAwait(false);
        if (!s.Enabled)
        {
            return new SkillRegisterResult(SkillRegisterOutcome.Disabled);
        }

        if (!SkillDigest.IsValidName(name))
        {
            return new SkillRegisterResult(SkillRegisterOutcome.BadName);
        }

        var read = await files.ReadAsync(name, s.Ceilings.MaxFileBytes, s.Ceilings.MaxFiles, ct).ConfigureAwait(false);
        if (read is null || !read.Any(f => f.Path == SkillDigest.EntryFile))
        {
            return new SkillRegisterResult(SkillRegisterOutcome.NotFound);
        }

        if (s.Ceilings.Violation(read) is { } reason)
        {
            return new SkillRegisterResult(SkillRegisterOutcome.TooLarge, Reason: reason);
        }

        var digest = SkillDigest.Compute(read);
        var entry = SkillText.Decode(read.First(f => f.Path == SkillDigest.EntryFile).Content);
        var version = new SkillVersion(name, digest, read.Sum(f => (long)f.Content.Length), trust, SkillState.Quarantined, SkillText.Description(entry), null, null, time.GetUtcNow());
        return await store.AddVersionAsync(version, actor, ct).ConfigureAwait(false)
            ? new SkillRegisterResult(SkillRegisterOutcome.Added, digest)
            : new SkillRegisterResult(SkillRegisterOutcome.Unchanged, digest);
    }

    /// <summary>The owner has seen the text and the diff. Quarantined to reviewed. No signature needed: it has no effect.</summary>
    public async Task<SkillActionOutcome> ReviewAsync(string name, string digest, string reviewer, CancellationToken ct)
    {
        var version = await store.FindAsync(name, digest, ct).ConfigureAwait(false);
        if (version is null)
        {
            return SkillActionOutcome.NotFound;
        }

        if (version.SourceTrust == SkillSourceTrust.Agent && !(await settings.GetAsync(ct).ConfigureAwait(false)).AllowAgentAuthored)
        {
            return SkillActionOutcome.AgentAuthoredNotAllowed;
        }

        return await store.TransitionAsync(name, digest, [SkillState.Quarantined], SkillState.Reviewed, reviewer, null, ct).ConfigureAwait(false)
            ? SkillActionOutcome.Done
            : SkillActionOutcome.WrongState;
    }

    /// <summary>
    /// Approves a reviewed version. Only a valid owner signature over <see cref="ArgsHashFor"/> approves; the approval and its audit row are
    /// written together, bound to the digest. A bearer token alone approves nothing.
    /// </summary>
    public async Task<SkillActionOutcome> ApproveAsync(string name, string digest, OwnerPayload payload, byte[] signature, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signature);
        var version = await store.FindAsync(name, digest, ct).ConfigureAwait(false);
        if (version is null)
        {
            return SkillActionOutcome.NotFound;
        }

        if (version.SourceTrust == SkillSourceTrust.Agent && !(await settings.GetAsync(ct).ConfigureAwait(false)).AllowAgentAuthored)
        {
            return SkillActionOutcome.AgentAuthoredNotAllowed;
        }

        if (version.State != SkillState.Reviewed)
        {
            return SkillActionOutcome.WrongState;
        }

        if (payload.Action != ApproveAction || !CryptographicOperations.FixedTimeEquals(payload.ArgsHash, ArgsHashFor(name, digest)))
        {
            return SkillActionOutcome.PayloadMismatch;
        }

        if (await verifier.VerifyAsync(payload, signature, time.GetUtcNow(), ct).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
        {
            return SkillActionOutcome.SignatureRefused;
        }

        return await store.TransitionAsync(name, digest, [SkillState.Reviewed], SkillState.Approved, payload.HumanId.ToString("D"), payload.ApprovalId.ToString("D"), ct).ConfigureAwait(false)
            ? SkillActionOutcome.Done
            : SkillActionOutcome.WrongState;
    }

    /// <summary>Withdraws a version from any state but revoked. Owner action; it only removes effect, so no signature is needed.</summary>
    public async Task<SkillActionOutcome> RevokeAsync(string name, string digest, string actor, CancellationToken ct)
    {
        if (await store.FindAsync(name, digest, ct).ConfigureAwait(false) is null)
        {
            return SkillActionOutcome.NotFound;
        }

        return await store.TransitionAsync(name, digest, [SkillState.Quarantined, SkillState.Reviewed, SkillState.Approved], SkillState.Revoked, actor, null, ct).ConfigureAwait(false)
            ? SkillActionOutcome.Done
            : SkillActionOutcome.WrongState;
    }

    /// <summary>Owner grants a skill to an agent. Off by default: with no grant row an agent sees and loads nothing.</summary>
    public Task GrantAsync(Guid agentId, string name, string actor, CancellationToken ct) =>
        SkillDigest.IsValidName(name) ? store.GrantAsync(agentId, name, actor, ct) : throw new ArgumentException("Not a valid skill name.", nameof(name));

    /// <summary>Owner removes a grant.</summary>
    public Task UngrantAsync(Guid agentId, string name, string actor, CancellationToken ct) => store.UngrantAsync(agentId, name, actor, ct);

    /// <summary>The skill folder names in the Vault that are valid skill names, sorted. No text. Empty when the module is off.</summary>
    public async Task<IReadOnlyList<string>> ListFolderNamesAsync(CancellationToken ct)
    {
        if (!(await settings.GetAsync(ct).ConfigureAwait(false)).Enabled)
        {
            return [];
        }

        return [.. (await files.ListNamesAsync(ct).ConfigureAwait(false)).Where(SkillDigest.IsValidName).Order(StringComparer.Ordinal)];
    }

    /// <summary>The skill names granted to one agent, sorted. Grants are off by default, so usually empty.</summary>
    public async Task<IReadOnlyList<string>> ListGrantsAsync(Guid agentId, CancellationToken ct) =>
        [.. (await store.ListGrantsAsync(agentId, ct).ConfigureAwait(false)).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The files of one version for the owner's review view (doc 99 section 3.8, PROPOSED). Reads the Vault folder, applies the ceilings and recomputes
    /// the digest; the files are returned only when they hash to <paramref name="digest"/>, so the owner reads exactly what an approval would bind.
    /// Reading changes no state and writes no audit row.
    /// </summary>
    public async Task<SkillFilesResult> ReadVersionFilesAsync(string name, string digest, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct).ConfigureAwait(false);
        if (!s.Enabled)
        {
            return new SkillFilesResult(SkillFilesOutcome.Disabled);
        }

        if (!SkillDigest.IsValidName(name) || await store.FindAsync(name, digest, ct).ConfigureAwait(false) is not { } version)
        {
            return new SkillFilesResult(SkillFilesOutcome.NotFound);
        }

        var read = await files.ReadAsync(name, s.Ceilings.MaxFileBytes, s.Ceilings.MaxFiles, ct).ConfigureAwait(false);
        if (read is null)
        {
            return new SkillFilesResult(SkillFilesOutcome.NotFound, version);
        }

        if (s.Ceilings.Violation(read) is not null)
        {
            return new SkillFilesResult(SkillFilesOutcome.TooLarge, version);
        }

        return string.Equals(SkillDigest.Compute(read), version.Digest, StringComparison.Ordinal)
            ? new SkillFilesResult(SkillFilesOutcome.Found, version, [.. read.OrderBy(f => f.Path, StringComparer.Ordinal)])
            : new SkillFilesResult(SkillFilesOutcome.TextChanged, version);
    }

    /// <summary>The short index for one agent: granted skills that have an approved version. Empty when the module is off or nothing is granted.</summary>
    public async Task<IReadOnlyList<SkillIndexEntry>> IndexForAsync(Guid agentId, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct).ConfigureAwait(false);
        if (!s.Enabled)
        {
            return [];
        }

        var entries = new List<SkillIndexEntry>();
        foreach (var name in (await store.ListGrantsAsync(agentId, ct).ConfigureAwait(false)).Order(StringComparer.Ordinal))
        {
            if (entries.Count >= s.IndexMaxEntries)
            {
                break;
            }

            if (await store.FindApprovedAsync(name, ct).ConfigureAwait(false) is { } approved)
            {
                entries.Add(new SkillIndexEntry(name, approved.Description ?? "(no description)"));
            }
        }

        return entries;
    }

    /// <summary>
    /// Returns the <c>SKILL.md</c> text of a granted, approved skill, after recomputing the Vault digest. A mismatch refuses, raises an integrity
    /// warning and never serves the changed text. Every outcome writes an audit row naming the digest.
    /// </summary>
    public async Task<SkillLoadResult> LoadAsync(Guid agentId, string name, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct).ConfigureAwait(false);
        var actor = "agent:" + agentId.ToString("D");
        if (!s.Enabled)
        {
            return new SkillLoadResult(SkillLoadOutcome.Disabled);
        }

        if (!SkillDigest.IsValidName(name) || !(await store.ListGrantsAsync(agentId, ct).ConfigureAwait(false)).Contains(name, StringComparer.Ordinal))
        {
            await RefusedAsync(name, string.Empty, actor + " not_granted", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.NotGranted);
        }

        if (await store.FindApprovedAsync(name, ct).ConfigureAwait(false) is not { } approved)
        {
            await RefusedAsync(name, string.Empty, actor + " not_approved", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.NotApproved);
        }

        var read = await files.ReadAsync(name, s.Ceilings.MaxFileBytes, s.Ceilings.MaxFiles, ct).ConfigureAwait(false);
        if (read is null)
        {
            await RefusedAsync(name, approved.Digest, actor + " files_missing", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.NotApproved, Digest: approved.Digest);
        }

        if (s.Ceilings.Violation(read) is not null)
        {
            await RefusedAsync(name, approved.Digest, actor + " too_large", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.TooLarge, Digest: approved.Digest);
        }

        var actual = SkillDigest.Compute(read);
        if (!string.Equals(actual, approved.Digest, StringComparison.Ordinal))
        {
            Warn(name, true);
            LogMismatch(_log, name, actual, approved.Digest);
            await RefusedAsync(name, approved.Digest, actor + " digest_mismatch", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.DigestMismatch, Digest: approved.Digest);
        }

        Warn(name, false);
        var entry = read.FirstOrDefault(f => f.Path == SkillDigest.EntryFile);
        if (entry is null)
        {
            await RefusedAsync(name, approved.Digest, actor + " no_entry_file", ct).ConfigureAwait(false);
            return new SkillLoadResult(SkillLoadOutcome.NotApproved, Digest: approved.Digest);
        }

        await store.AppendAuditAsync(new SkillAuditEntry(name, approved.Digest, SkillAuditActions.Load, actor, time.GetUtcNow()), ct).ConfigureAwait(false);
        LogLoaded(_log, name, approved.Digest, agentId);
        return new SkillLoadResult(SkillLoadOutcome.Loaded, SkillText.Decode(entry.Content), approved.Digest, approved.SourceTrust);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skill {Name} fails closed: the Vault files hash to {Actual}, the approved digest is {Approved}.")]
    private static partial void LogMismatch(ILogger logger, string name, string actual, string approved);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skill {Name} digest {Digest} loaded for agent {Agent}.")]
    private static partial void LogLoaded(ILogger logger, string name, string digest, Guid agent);

    private async Task RefusedAsync(string name, string digest, string detail, CancellationToken ct)
    {
        try
        {
            await store.AppendAuditAsync(new SkillAuditEntry(name, digest, SkillAuditActions.LoadRefused, detail, time.GetUtcNow()), ct).ConfigureAwait(false);
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            // No database: nothing was served, and nothing can be granted either, so the refusal stands without its row.
        }
    }

    private void Warn(string name, bool on)
    {
        lock (_warningLock)
        {
            _integrityWarnings.Remove(name);
            if (on)
            {
                _integrityWarnings.Add(name);
            }
        }
    }
}
