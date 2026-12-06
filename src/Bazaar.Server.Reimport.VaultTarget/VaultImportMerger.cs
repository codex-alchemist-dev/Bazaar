using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;

namespace Bazaar.Server.Reimport.VaultTarget;

/// <summary>What a Vault merge on an import branch did.</summary>
public enum VaultMergeStatus
{
    /// <summary>The import branch merged and the Vault has a new head.</summary>
    Merged,

    /// <summary>The Vault already had this content; nothing changed.</summary>
    UpToDate,

    /// <summary>Overlapping edits. Main is untouched and the import branch is kept; <see cref="VaultMergeOutcome.Conflicts"/> says which file.</summary>
    Conflicted,

    /// <summary>The path needs the owner's approval and it was not given. Nothing was written.</summary>
    ApprovalRequired,

    /// <summary>The Vault writer refused the branch (for example a frozen decision record). Nothing was merged.</summary>
    Refused,

    /// <summary>No Vault writer or repository is bound. Nothing was written.</summary>
    Unavailable,
}

/// <summary>The result of <see cref="VaultImportMerger.MergeAsync"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="NewHead">The Vault head after the merge, or null when nothing merged.</param>
/// <param name="Branch">The import branch, kept on a conflict.</param>
/// <param name="Conflicts">One row per conflicting file: the field is the path and the three values are git blob ids (doc 76 section 6.5).</param>
/// <param name="Paths">The paths the writer reported (conflicting or refused).</param>
public sealed record VaultMergeOutcome(
    VaultMergeStatus Status, string? NewHead, string Branch, IReadOnlyList<FieldConflict> Conflicts, IReadOnlyList<string> Paths);

/// <summary>
/// The Vault three-way merge on an import branch (doc 76 section 6.5, doc 18). It does not merge text itself: it puts the incoming file on a
/// branch cut from the base commit and asks <see cref="IVaultWriter"/>, the one write path of the repository, to merge it into the head.
/// Non-overlapping edits merge; overlapping edits abort and keep the branch, and the outcome carries one conflict row per file with the
/// three blob ids. Paths under the merge-approval list wait for the owner even when the merge would be clean, and <c>merge=union</c> is never
/// used because the writer does the merge. A resolution comes back as a new commit through the same writer, by the deciding principal.
/// </summary>
public sealed class VaultImportMerger(IVaultWriter? writer, IVaultImportBranches? branches, IVaultMergePolicy policy)
{
    /// <summary>The kind of the conflict rows.</summary>
    public const string TargetKind = "vault_file";

    /// <summary>True when a writer and a repository are bound.</summary>
    public bool IsAvailable => writer is not null && branches is not null;

    /// <summary>
    /// Merges <paramref name="theirs"/> into the Vault head for <paramref name="path"/> as <paramref name="actor"/>. <paramref name="baseCommit"/>
    /// is the commit the snapshot recorded (doc 76 section 6.3); the incoming file is cut from there so git sees both sides' changes.
    /// </summary>
    public async ValueTask<VaultMergeOutcome> MergeAsync(
        Guid sessionId, string path, string baseCommit, string theirs, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(theirs);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(attribution);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseCommit);
        var branch = BranchName(sessionId, path);
        if (writer is null || branches is null)
        {
            return new VaultMergeOutcome(VaultMergeStatus.Unavailable, null, branch, [], []);
        }

        if (!IsSafePath(path))
        {
            return new VaultMergeOutcome(VaultMergeStatus.Refused, null, branch, [], [path]);
        }

        // The approval gate is checked before anything is created: an unapproved Constitution change leaves no branch behind.
        if (policy.RequiresOwnerApproval(path) && !await policy.IsApprovedAsync(sessionId, path, ct).ConfigureAwait(false))
        {
            return new VaultMergeOutcome(VaultMergeStatus.ApprovalRequired, null, branch, [], [path]);
        }

        var tip = await branches.CreateImportBranchAsync(
            branch, baseCommit, path, theirs, actor, $"Re-import {attribution.Via}: {path}", ct).ConfigureAwait(false);
        var result = await writer.SubmitAsync(
            new VaultEditRequest(
                DocIdOf(path), baseCommit, branch, actor.ToString(), GcId: null, TaskId: null,
                ExtraTrailers: [new("Bazaar-Via", attribution.Via)]),
            ct).ConfigureAwait(false);

        switch (result.Outcome)
        {
            case VaultEditOutcome.Merged:
                return new VaultMergeOutcome(VaultMergeStatus.Merged, result.NewCommit, branch, [], []);
            case VaultEditOutcome.UpToDate:
                return new VaultMergeOutcome(VaultMergeStatus.UpToDate, result.NewCommit, branch, [], []);
            case VaultEditOutcome.Conflicted:
                var conflicts = new List<FieldConflict>();
                foreach (var conflicted in result.ConflictPaths)
                {
                    var head = await branches.HeadAsync(ct).ConfigureAwait(false);
                    conflicts.Add(new FieldConflict(
                        TargetKind, conflicted, conflicted,
                        BlobId(await branches.ReadAtAsync(baseCommit, conflicted, ct).ConfigureAwait(false)),
                        BlobId(await branches.ReadAtAsync(head, conflicted, ct).ConfigureAwait(false)),
                        BlobId(conflicted == path ? theirs : await branches.ReadAtAsync(tip, conflicted, ct).ConfigureAwait(false))));
                }

                return new VaultMergeOutcome(VaultMergeStatus.Conflicted, null, branch, conflicts, result.ConflictPaths);
            default:
                return new VaultMergeOutcome(VaultMergeStatus.Refused, null, branch, [], result.ConflictPaths);
        }
    }

    /// <summary>The import branch for one file of one session: <c>import/&lt;session&gt;/&lt;short path hash&gt;</c>.</summary>
    public static string BranchName(Guid sessionId, string path) =>
        $"import/{sessionId:N}/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..8]}";

    /// <summary>
    /// The git blob id of <paramref name="text"/> (SHA-1 of <c>blob &lt;length&gt;\0&lt;bytes&gt;</c>), or null for a missing file. It is an
    /// identifier that matches what git shows, not a security hash.
    /// </summary>
#pragma warning disable CA5350 // Git object ids are SHA-1 by definition; this is a label for a file version, never a trust decision.
    public static string? BlobId(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
        return Convert.ToHexStringLower(SHA1.HashData([.. header, .. bytes]));
    }
#pragma warning restore CA5350

    /// <summary>True for a relative <c>.md</c> path with '/' separators, no empty, dot or dot-dot segment and nothing under <c>.git</c>.</summary>
    public static bool IsSafePath(string path) =>
        path.Length is > 0 and <= 512
        && path.EndsWith(".md", StringComparison.Ordinal)
        && path.All(c => c >= ' ' && c != '\\' && c != '\u007f')
        && path.Split('/').All(s => s.Length > 0 && s is not ("." or "..") && !s.StartsWith(".git", StringComparison.Ordinal));

    private static Guid DocIdOf(string path) => new(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 16));
}
