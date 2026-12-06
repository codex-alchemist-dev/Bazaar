using System.Runtime.CompilerServices;
using Cdax.Core;

namespace Bazaar.Server.Narrative;

/// <summary>
/// A test fake: no composition registers it. Lines kept for the life of the server process, append-only (no update or delete exists on <see cref="INarrativeStore"/>). The
/// <c>narrative_event</c> migration ships with the module; with no database the host registers <see cref="UnavailableNarrativeStore"/> instead (owner, 2026-12-06).
/// </summary>
public sealed class InProcessNarrativeStore : INarrativeStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Kind, string Id), List<NarrativeEvent>> _subjects = [];

    /// <inheritdoc />
    public ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        lock (_gate)
        {
            var key = (evt.SubjectKind, evt.SubjectId);
            if (!_subjects.TryGetValue(key, out var list))
            {
                list = [];
                _subjects[key] = list;
            }

            list.Add(evt);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, [EnumeratorCancellation] CancellationToken ct)
    {
        NarrativeEvent[] snapshot;
        lock (_gate)
        {
            snapshot = _subjects.TryGetValue((subjectKind, subjectId), out var list)
                ? [.. list.OrderBy(e => e.OccurredAt)]
                : [];
        }

        foreach (var evt in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            yield return evt;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>
/// The reader (doc 76 section 8.4). A line is shown only when the access policy says this reader could read the GC, task or file it
/// describes; otherwise it is hidden, not redacted, so private DMs and private Vault areas never leak through a narrative line. With
/// no policy, or a policy that throws, nothing is shown (fail closed).
/// </summary>
public sealed class NarrativeReader(INarrativeStore store, INarrativeAccessPolicy? policy) : INarrativeReader
{
    /// <inheritdoc />
    public async IAsyncEnumerable<NarrativeEvent> ReadAsync(
        string subjectKind, string subjectId, Principal reader, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (policy is null)
        {
            yield break;
        }

        await foreach (var evt in store.ReadAsync(subjectKind, subjectId, ct).ConfigureAwait(false))
        {
            if (await CanReadAsync(reader, evt, ct).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
    }

    private async ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct)
    {
        try
        {
            return await policy!.CanReadAsync(reader, evt, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
