using Cdax.Core;

namespace Bazaar.Server.Reimport.VaultTarget;

/// <summary>
/// The Vault file re-import target, <see cref="TargetWriteMode.GitMerge"/> (doc 76 sections 6.4 and 6.5). An object is a Markdown file whose id
/// is its path; its one field, <c>content</c>, is the file text. The service compares and resolves the field like any other. When a change
/// is to be written, the target never writes the working tree: it hands the text to <see cref="VaultImportMerger"/>, which merges on an
/// import branch through the Vault writer, so a write is a git merge commit by the acting principal and the writer's rules apply (frozen
/// decisions, the single write lane). A path under the merge-approval list waits for the owner even when the merge is clean. Conflicts
/// the writer finds (the head moved since the diff) come back as data and keep the import branch.
/// </summary>
/// <remarks>
/// Resolved fields are applied against the Vault head, which is the snapshot base for a clean field (ours equals base). The merge of two
/// real edits of one file, from the snapshot's base commit, is <see cref="VaultImportMerger.MergeAsync"/>; the service's per-field resolver
/// reports such a file as a conflict first, so the git merge is for the caller that holds the snapshot's commit.
/// </remarks>
public sealed class VaultFileTarget(VaultImportMerger merger, IVaultImportBranches? branches) : IReimportTarget
{
    /// <summary>The target kind.</summary>
    public const string TargetKind = VaultImportMerger.TargetKind;

    /// <summary>The one field of a Vault file object.</summary>
    public const string ContentField = "content";

    /// <summary>The path needs the owner's approval, which has not been given.</summary>
    public const string ApprovalRequired = "vault_approval_required";

    /// <summary>The merge found overlapping edits; the import branch is kept.</summary>
    public const string Conflict = "vault_merge_conflict";

    /// <summary>The Vault writer refused the change.</summary>
    public const string Refused = "vault_refused";

    /// <summary>No Vault writer or repository is bound.</summary>
    public const string Unavailable = "vault_unavailable";

    /// <summary>The offered field is not <see cref="ContentField"/>, or its value is missing.</summary>
    public const string UnsupportedField = "vault_unsupported_field";

    /// <inheritdoc />
    public string Kind => TargetKind;

    /// <inheritdoc />
    public TargetWriteMode Mode => TargetWriteMode.GitMerge;

    /// <inheritdoc />
    public IFieldProjection Projection => IdentityFieldProjection.Instance;

    /// <inheritdoc />
    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } =
        new HashSet<ConflictChoice> { ConflictChoice.TakeTheirs, ConflictChoice.KeepOurs };

    /// <inheritdoc />
    public ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct) =>
        ValueTask.FromResult(merger.IsAvailable && VaultImportMerger.IsSafePath(targetId));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct)
    {
        if (branches is null || !VaultImportMerger.IsSafePath(targetId))
        {
            return new Dictionary<string, string?>();
        }

        var head = await branches.HeadAsync(ct).ConfigureAwait(false);
        return await branches.ReadAtAsync(head, targetId, ct).ConfigureAwait(false) is { } text
            ? new Dictionary<string, string?>(StringComparer.Ordinal) { [ContentField] = text }
            : new Dictionary<string, string?>();
    }

    /// <inheritdoc />
    public async ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count != 1 || !fields.TryGetValue(ContentField, out var content) || content is null)
        {
            return WriteResult.Refused(UnsupportedField, "A Vault file has one field, content, and a re-import never clears it.");
        }

        if (!merger.IsAvailable || branches is null)
        {
            return WriteResult.Refused(Unavailable, "No Vault writer is bound.");
        }

        var head = await branches.HeadAsync(ct).ConfigureAwait(false);
        var outcome = await merger.MergeAsync(attribution.SessionId, targetId, head, content, actor, attribution, ct).ConfigureAwait(false);
        return outcome.Status switch
        {
            VaultMergeStatus.Merged or VaultMergeStatus.UpToDate => WriteResult.Written(outcome.NewHead),
            VaultMergeStatus.ApprovalRequired => WriteResult.Refused(ApprovalRequired, "This path needs the owner's approval before a re-import may change it."),
            VaultMergeStatus.Conflicted => WriteResult.Refused(Conflict, $"Overlapping edits; the import branch {outcome.Branch} was kept."),
            VaultMergeStatus.Unavailable => WriteResult.Refused(Unavailable, "No Vault writer is bound."),
            _ => WriteResult.Refused(Refused, "The Vault writer refused the change."),
        };
    }
}
