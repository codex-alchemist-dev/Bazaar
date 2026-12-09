using System.Security.Cryptography;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Shared AES-256-GCM wrap for 32-byte KEKs held in memory. Each wrap has a fresh random nonce and is laid out as
/// nonce | ciphertext | tag, with the caller's associated data authenticated. Providers differ only in how the key
/// is stored on disk (see <see cref="FileKekProvider"/> and <see cref="DpapiKekProvider"/>).
/// <para>
/// It is also the versioned provider of doc 14 ("Versioned KEK ids, rotation within one kind", PROPOSED): with a <see cref="IKekKeysetStore"/> it holds a
/// keyset (one active generation, a candidate while a rotation is staged, retained generations) and opens a wrap by the exact id stored beside it
/// (<see cref="KekIdGrammar"/>). Without a store it is the single key of earlier releases: its id is taken as it is, nothing is validated, and
/// <see cref="CanCreateGenerations"/> is false. Generation 1 uses the key the subclass opened (the key file, never rewritten); later generations live
/// in the keyset store.
/// </para>
/// </summary>
public abstract class AesGcmKekProvider : IVersionedKekProvider, IDisposable
{
    private const int _nonceSize = 12;
    private const int _tagSize = 16;

    private readonly SemaphoreSlim _mutate = new(1, 1);
    private readonly IKekKeysetStore? _store;
    private readonly TimeProvider _time;
    private readonly Dictionary<int, Held> _held = [];
    private volatile Snapshot _snapshot;
    private int _next;
    private bool _disposed;

    /// <summary>Takes ownership of <paramref name="key"/>; it is cleared on <see cref="Dispose"/>. One generation, no keyset.</summary>
    protected AesGcmKekProvider(string kekId, byte[] key)
    {
        BaseKekId = kekId;
        _time = TimeProvider.System;
        _held[1] = new Held(KekGenerationState.Active, null, null, key);
        _next = 2;
        _snapshot = Publish(1);
    }

    /// <summary>
    /// A provider over a keyset. Takes ownership of <paramref name="generationOneKey"/> and of the keys in <paramref name="loaded"/> (null means the store
    /// holds nothing yet: generation 1 only, active).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="baseKekId"/> is not a base id (<see cref="KekIdGrammar"/>).</exception>
    /// <exception cref="InvalidDataException">The loaded keyset does not fit this provider.</exception>
    protected AesGcmKekProvider(string baseKekId, byte[] generationOneKey, IKekKeysetStore store, KekKeysetState? loaded, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!KekIdGrammar.TryParse(baseKekId, out var parsed, out var generation) || generation != 1 || parsed != baseKekId)
        {
            throw new ArgumentException($"'{baseKekId}' is not a base KEK id of the form <kind>-kek-v<format>.", nameof(baseKekId));
        }

        BaseKekId = baseKekId;
        _store = store;
        _time = time ?? TimeProvider.System;
        if (loaded is null)
        {
            _held[1] = new Held(KekGenerationState.Active, null, null, generationOneKey);
            _next = 2;
            _snapshot = Publish(1);
            return;
        }

        foreach (var entry in loaded.Entries)
        {
            var key = entry.Generation == 1 ? generationOneKey : entry.Key;
            if (key is not { Length: KekKeyFile.KeySize })
            {
                throw new InvalidDataException($"The KEK keyset holds no 32-byte key for generation {entry.Generation}.");
            }

            _held[entry.Generation] = new Held(entry.State, entry.CreatedAt, entry.RetiredAt, key);
        }

        if (!_held.ContainsKey(1) || !_held.ContainsKey(loaded.Active))
        {
            throw new InvalidDataException("The KEK keyset does not name generation 1 and its active generation.");
        }

        _next = loaded.Next;
        _snapshot = Publish(loaded.Active);
    }

    /// <inheritdoc />
    public string KekId => _snapshot.ActiveId;

    /// <inheritdoc />
    public string BaseKekId { get; }

    /// <inheritdoc />
    public bool CanCreateGenerations => _store is not null;

    /// <inheritdoc />
    public int ActiveGeneration => _snapshot.Active;

    /// <inheritdoc />
    public IReadOnlyList<KekGenerationInfo> Generations => _snapshot.Infos;

    /// <inheritdoc />
    public IReadOnlyList<int> RetainedGenerations => _snapshot.Infos.Where(i => i.State == KekGenerationState.Retained).Select(i => i.Generation).ToList();

    /// <inheritdoc />
    public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = _snapshot;
        return ValueTask.FromResult(WrapWith(snapshot.Keys[snapshot.Active], dek.Span, associatedData.Span));
    }

    /// <inheritdoc />
    public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = _snapshot;
        if (keyId is null || !snapshot.ById.TryGetValue(keyId, out var generation))
        {
            throw new KekUnwrapException("The wrapped key was sealed under a KEK this provider does not hold.");
        }

        return ValueTask.FromResult(UnwrapWith(snapshot.Keys[generation], wrappedDek.Span, associatedData.Span));
    }

    /// <inheritdoc />
    public IKekProvider GetGeneration(int generation)
    {
        var snapshot = _snapshot;
        if (!snapshot.Keys.ContainsKey(generation))
        {
            throw new KekUnwrapException("This provider does not hold that KEK generation.");
        }

        return new GenerationView(this, generation, IdOf(generation));
    }

    /// <inheritdoc />
    public async ValueTask<IKekProvider> CreateCandidateGenerationAsync(CancellationToken cancellationToken)
    {
        if (_store is null)
        {
            throw new NotSupportedException("This KEK provider holds no keyset, so it cannot create a new generation.");
        }

        await _mutate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_held.Values.Any(h => h.State == KekGenerationState.Candidate))
            {
                throw new InvalidOperationException("A KEK generation candidate already exists; activate or discard it first.");
            }

            var generation = _next;
            var key = RandomNumberGenerator.GetBytes(KekKeyFile.KeySize);
            var added = new Held(KekGenerationState.Candidate, _time.GetUtcNow(), null, key);
            await SaveAsync(Entries(replace: (generation, added)), _snapshot.Active, generation + 1, cancellationToken).ConfigureAwait(false);
            _held[generation] = added;
            _next = generation + 1;
            _snapshot = Publish(_snapshot.Active);
            return new GenerationView(this, generation, IdOf(generation));
        }
        finally
        {
            _mutate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask ActivateAsync(int generation, CancellationToken cancellationToken)
    {
        var store = _store ?? throw new NotSupportedException("This KEK provider holds no keyset.");
        await _mutate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!_held.TryGetValue(generation, out var candidate) || candidate.State != KekGenerationState.Candidate)
            {
                throw new InvalidOperationException($"KEK generation {generation} is not the candidate; only a candidate can be activated.");
            }

            var now = _time.GetUtcNow();
            var previous = _snapshot.Active;
            var retired = _held[previous] with { State = KekGenerationState.Retained, RetiredAt = now };
            var activated = candidate with { State = KekGenerationState.Active };
            var entries = Entries(replace: (previous, retired), also: (generation, activated));

            // The one atomic step: after a crash the keyset on disk names the old active generation or the new one.
            await store.SaveAsync(new KekKeysetState(generation, _next, entries), cancellationToken).ConfigureAwait(false);
            _held[previous] = retired;
            _held[generation] = activated;
            _snapshot = Publish(generation);
        }
        finally
        {
            _mutate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DiscardCandidateAsync(int generation, CancellationToken cancellationToken)
    {
        await _mutate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!_held.TryGetValue(generation, out var candidate) || candidate.State != KekGenerationState.Candidate)
            {
                throw new InvalidOperationException($"KEK generation {generation} is not the candidate; only a candidate can be discarded.");
            }

            await RemoveAsync(generation, candidate, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _mutate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DeleteRetiredAsync(int generation, CancellationToken cancellationToken)
    {
        await _mutate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (generation == 1)
            {
                throw new InvalidOperationException("KEK generation 1 is the anchor key file and is not deleted by a rotation; remove it by hand once the key root's backups no longer need it.");
            }

            if (!_held.TryGetValue(generation, out var retained) || retained.State != KekGenerationState.Retained)
            {
                throw new InvalidOperationException($"KEK generation {generation} is not a retained generation; only a retained generation can be deleted.");
            }

            await RemoveAsync(generation, retained, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _mutate.Release();
        }
    }

    /// <summary>Clears the key bytes held in memory.</summary>
    public void Dispose()
    {
        _mutate.Wait();
        try
        {
            _disposed = true;
            foreach (var held in _held.Values)
            {
                CryptographicOperations.ZeroMemory(held.Key);
            }
        }
        finally
        {
            _mutate.Release();
        }

        GC.SuppressFinalize(this);
    }

    private static byte[] WrapWith(byte[] key, ReadOnlySpan<byte> dek, ReadOnlySpan<byte> associatedData)
    {
        var nonce = RandomNumberGenerator.GetBytes(_nonceSize);
        var cipher = new byte[dek.Length];
        var tag = new byte[_tagSize];
        using (var aes = new AesGcm(key, _tagSize))
        {
            aes.Encrypt(nonce, dek, cipher, tag, associatedData);
        }

        var wrapped = new byte[nonce.Length + cipher.Length + tag.Length];
        nonce.CopyTo(wrapped, 0);
        cipher.CopyTo(wrapped, nonce.Length);
        tag.CopyTo(wrapped, nonce.Length + cipher.Length);
        return wrapped;
    }

    private static byte[] UnwrapWith(byte[] key, ReadOnlySpan<byte> wrapped, ReadOnlySpan<byte> associatedData)
    {
        if (wrapped.Length < _nonceSize + _tagSize)
        {
            throw new KekUnwrapException("The wrapped key is too short.");
        }

        var nonce = wrapped[.._nonceSize];
        var cipher = wrapped[_nonceSize..^_tagSize];
        var tag = wrapped[^_tagSize..];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, _tagSize);
            aes.Decrypt(nonce, cipher, tag, plain, associatedData);
        }
        catch (CryptographicException)
        {
            Array.Clear(plain);
            throw new KekUnwrapException("The wrapped key does not authenticate under this KEK and associated data.");
        }

        return plain;
    }

    private string IdOf(int generation) => _store is null ? BaseKekId : KekIdGrammar.Format(BaseKekId, generation);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private async ValueTask RemoveAsync(int generation, Held held, CancellationToken cancellationToken)
    {
        var remaining = _held.Where(p => p.Key != generation).Select(p => ToEntry(p.Key, p.Value)).OrderBy(e => e.Generation).ToList();
        await SaveAsync(remaining, _snapshot.Active, _next, cancellationToken).ConfigureAwait(false);
        _held.Remove(generation);
        _snapshot = Publish(_snapshot.Active);
        CryptographicOperations.ZeroMemory(held.Key);
    }

    private ValueTask SaveAsync(List<KekKeysetEntry> entries, int active, int next, CancellationToken cancellationToken) =>
        _store!.SaveAsync(new KekKeysetState(active, next, entries), cancellationToken);

    private List<KekKeysetEntry> Entries(
        (int Generation, Held Held) replace,
        (int Generation, Held Held)? also = null)
    {
        var map = _held.ToDictionary(p => p.Key, p => p.Value);
        map[replace.Generation] = replace.Held;
        if (also is { } extra)
        {
            map[extra.Generation] = extra.Held;
        }

        return map.Select(p => ToEntry(p.Key, p.Value)).OrderBy(e => e.Generation).ToList();
    }

    private KekKeysetEntry ToEntry(int generation, Held held) =>
        new(generation, held.State, held.CreatedAt ?? _time.GetUtcNow(), held.RetiredAt, generation == 1 ? null : held.Key);

    private Snapshot Publish(int active)
    {
        var keys = new Dictionary<int, byte[]>();
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        var infos = new List<KekGenerationInfo>();
        foreach (var (generation, held) in _held.OrderBy(p => p.Key))
        {
            var id = IdOf(generation);
            keys[generation] = held.Key;
            byId[id] = generation;
            infos.Add(new KekGenerationInfo(generation, id, held.State, held.CreatedAt, held.RetiredAt));
        }

        return new Snapshot(active, IdOf(active), keys, byId, infos);
    }

    private sealed record Held(KekGenerationState State, DateTimeOffset? CreatedAt, DateTimeOffset? RetiredAt, byte[] Key);

    private sealed record Snapshot(int Active, string ActiveId, Dictionary<int, byte[]> Keys, Dictionary<string, int> ById, IReadOnlyList<KekGenerationInfo> Infos);

    private sealed class GenerationView(AesGcmKekProvider owner, int generation, string id) : IKekProvider
    {
        public string KekId { get; } = id;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = owner._snapshot;
            if (!snapshot.Keys.TryGetValue(generation, out var key))
            {
                throw new KekUnwrapException("This provider no longer holds that KEK generation.");
            }

            return ValueTask.FromResult(WrapWith(key, dek.Span, associatedData.Span));
        }

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(keyId, KekId, StringComparison.Ordinal))
            {
                throw new KekUnwrapException("The wrapped key was sealed under a KEK this provider does not hold.");
            }

            var snapshot = owner._snapshot;
            if (!snapshot.Keys.TryGetValue(generation, out var key))
            {
                throw new KekUnwrapException("This provider no longer holds that KEK generation.");
            }

            return ValueTask.FromResult(UnwrapWith(key, wrappedDek.Span, associatedData.Span));
        }
    }
}
