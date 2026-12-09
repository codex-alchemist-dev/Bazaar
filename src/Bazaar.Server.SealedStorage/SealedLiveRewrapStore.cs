using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The re-wrap store the KEK generation jobs discover for sealed storage (doc 61, doc 14 "Retired generation cleanup and the re-wrap pass"). Unlike
/// <see cref="SealedScopeRewrapStore"/> (the offline <c>kek rewrap</c> command, a (from, to) pair, host stopped), it works on the registered
/// <see cref="SealedStore"/> while the host serves requests: a scope's key header is replaced under the same per-scope gate every scope operation takes, with
/// one compare-and-set and a header written beside the old one and renamed over it, so a crash leaves one whole header and the data files are never touched.
/// When a scope is in use for longer than <see cref="BusyAfter"/> the store throws <see cref="KekRewrapBusyException"/>; the job reports that as a deferral
/// (not a failure), keeps every generation, and the next run resumes (rows already on the active KEK are skipped by the re-wrap itself). If the scope index
/// itself is still wrapped under a retained generation and not open yet (the live store cannot open it), only the index row is offered, so the first run moves the index and a
/// later run the scopes. Each moved header is audited by the store's <see cref="ISealAuditSink"/> (<c>seal.rewrap</c>) and the pass by the KEK audit.
/// </summary>
public sealed class SealedLiveRewrapStore(Func<SealedStore> store) : IKekGenerationKeyedRewrapStore
{
    /// <summary>The longest a scope may be in use before the store gives up and defers.</summary>
    public TimeSpan BusyAfter { get; init; } = TimeSpan.FromSeconds(2);

    private IReadOnlyList<string>? _names;

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        var sealedStore = store();
        if (afterKey is null)
        {
            // A new walk: list once at its start; the walk must not depend on an index that its own progress rewrites.
            _names = null;
        }

        if (_names is null)
        {
            var index = sealedStore.ReadKeyHeader(SealedStore.IndexScopeName);
            if (index is null)
            {
                _names = [];
            }
            else if (!sealedStore.IndexScopeOpen && !string.Equals(index.Value.KekId, sealedStore.ActiveKekId, StringComparison.Ordinal))
            {
                _names = [SealedStore.IndexScopeName];
            }
            else
            {
                _names = await sealedStore.ScopeNamesForRewrapAsync(ct).ConfigureAwait(false);
            }
        }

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
            rows.Add(sealedStore.ReadKeyHeader(scope) is { } header
                ? new KekKeyedWrapRecord(scope, header.KekId, header.Wrapped, kekId => SealFormat.DekAad(scope, kekId))
                : new KekKeyedWrapRecord(scope, string.Empty, [], kekId => SealFormat.DekAad(scope, kekId)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
        await store().ReplaceKeyHeaderAsync(key, expected, replacement, kekId, ct, BusyAfter).ConfigureAwait(false);
}
