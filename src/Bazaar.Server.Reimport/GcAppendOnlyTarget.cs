using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>
/// The GC message target (doc 76 section 11). It is <see cref="TargetWriteMode.AppendOnly"/>: it can only call <see cref="IGcAppendOnlyWriter"/>,
/// which has no update, delete or overwrite, so it never edits or deletes a GC row, version or event. Rules, in order:
/// a message that is missing, not import-origin, or tombstoned is never written. An import-origin message nobody has edited since the import
/// gets a new version with the "edited" marker (the old body stays stored). In every other case, including any conflict, the incoming body
/// is appended as a new import-origin entry beside a system note, and the old message stays untouched. There is no manual value choice.
/// </summary>
public sealed class GcAppendOnlyTarget(IGcImportedMessageReader reader, IGcAppendOnlyWriter writer) : IReimportTarget
{
    /// <summary>The target kind.</summary>
    public const string TargetKind = "gc_message";

    /// <summary>The one re-importable field.</summary>
    public const string BodyField = "body";

    /// <summary>Stable refusal codes.</summary>
    public const string NotReimportable = "gc_not_reimportable";

    /// <summary>An unsupported field was offered.</summary>
    public const string UnsupportedField = "gc_unsupported_field";

    /// <inheritdoc />
    public string Kind => TargetKind;

    /// <inheritdoc />
    public TargetWriteMode Mode => TargetWriteMode.AppendOnly;

    /// <inheritdoc />
    public IFieldProjection Projection => IdentityFieldProjection.Instance;

    /// <inheritdoc />
    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } = new HashSet<ConflictChoice> { ConflictChoice.KeepOurs, ConflictChoice.TakeTheirs };

    /// <inheritdoc />
    public async ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct)
    {
        var state = await reader.ReadAsync(targetId, ct);
        return state is { ImportOrigin: true, Tombstoned: false };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct)
    {
        var state = await reader.ReadAsync(targetId, ct);
        return state is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [BodyField] = state.Body };
    }

    /// <inheritdoc />
    public async ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Keys.Any(f => !string.Equals(f, BodyField, StringComparison.Ordinal)))
        {
            return WriteResult.Refused(UnsupportedField, "Only the body of an import-origin GC message can be re-imported.");
        }

        if (!fields.TryGetValue(BodyField, out var body) || body is null)
        {
            return WriteResult.Refused(UnsupportedField, "A re-import never clears a GC message body.");
        }

        var state = await reader.ReadAsync(targetId, ct);
        if (state is not { ImportOrigin: true, Tombstoned: false })
        {
            return WriteResult.Refused(NotReimportable, "Only import-origin, non-erased GC messages are re-importable.");
        }

        if (!state.EditedSinceImport)
        {
            var version = await writer.AppendEditedVersionAsync(targetId, body, actor, attribution, ct);
            return WriteResult.Written(version);
        }

        var entry = await writer.AppendImportMessageAsync(targetId, body, actor, attribution, ct);
        await writer.AppendSystemNoteAsync(
            targetId,
            $"Re-import {attribution.Via} appended a changed copy of this imported message; the edited message was left as it is.",
            actor, attribution, ct);
        return WriteResult.Written(entry);
    }
}
