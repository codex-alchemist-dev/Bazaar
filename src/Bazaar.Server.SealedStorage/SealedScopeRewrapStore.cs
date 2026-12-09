using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The text-keyed re-wrap store over the key headers of every sealed scope (doc 61 WP9, doc 14 rotation). A scope's name is the row key, its
/// wrapped data key is the wrap, and the associated data is the scope-and-KEK binding the store uses, so <see cref="KekRewriter"/> moves
/// each header from the old KEK to the new one without touching a single data file. Scope names come from the authenticated scope index;
/// a listed scope whose header is gone or malformed is returned with an empty wrap, which the rewrap reports as failed (never skipped).
/// Run it with the host stopped, like the other re-wrap stores.
/// </summary>
public sealed class SealedScopeRewrapStore : IKekKeyedRewrapStore
{
    private readonly SealedStore _store;
    private IReadOnlyList<string>? _names;

    /// <summary>
    /// Opens the index with whichever of <paramref name="from"/> and <paramref name="to"/> currently wraps it, so a rerun after the index
    /// itself was moved still lists every scope.
    /// </summary>
    public SealedScopeRewrapStore(string rootPath, IKekProvider from, IKekProvider to, ISealAnchor anchor, ISealAuditSink audit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _store = new SealedStore(new SealedStoreOptions { RootPath = rootPath }, new RewrapReadKek(rootPath, from, to), anchor, audit);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        // Listed once: the walk must not depend on an index that its own progress is rewriting.
        _names ??= await _store.ScopeNamesForRewrapAsync(ct).ConfigureAwait(false);
        var rows = new List<KekKeyedWrapRecord>(limit);
        foreach (var name in _names)
        {
            if (rows.Count == limit)
            {
                break;
            }

            if (afterKey is not null && string.CompareOrdinal(name, afterKey) <= 0)
            {
                continue;
            }

            var scope = name;
            rows.Add(_store.ReadKeyHeader(scope) is { } header
                ? new KekKeyedWrapRecord(scope, header.KekId, header.Wrapped, kekId => SealFormat.DekAad(scope, kekId))
                : new KekKeyedWrapRecord(scope, string.Empty, [], kekId => SealFormat.DekAad(scope, kekId)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
        await _store.ReplaceKeyHeaderAsync(key, expected, replacement, kekId, ct).ConfigureAwait(false);

    /// <summary>A read-only KEK view for opening the index mid-rewrap: it names whichever KEK the index header on disk says wraps it.</summary>
    private sealed class RewrapReadKek(string rootPath, IKekProvider from, IKekProvider to) : IKekProvider
    {
        public string KekId
        {
            get
            {
                var header = SealedStore.ReadKeyHeaderAt(rootPath, SealedStore.IndexScopeName);
                return header is { } h && string.Equals(h.KekId, to.KekId, StringComparison.Ordinal) ? to.KekId : from.KekId;
            }
        }

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The rewrap reader never wraps.");

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            string.Equals(keyId, to.KekId, StringComparison.Ordinal)
                ? to.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken)
                : from.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken);
    }
}
