using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>Opens a KEK provider of a given kind (<c>file</c>, <c>dpapi</c>, <c>tpm</c>) from the host's key root. Never creates a key unless asked.</summary>
internal interface IScopeKekOpener
{
    /// <summary>Opens the provider of <paramref name="kind"/>. A missing key is created only when <paramref name="create"/> is true.</summary>
    /// <exception cref="KekMissingException">The key is missing and <paramref name="create"/> is false.</exception>
    IKekProvider Open(string kind, bool create);

    /// <summary>True when a key file for the kind already exists.</summary>
    bool KeyExists(string kind);

    /// <summary>Removes the key file of a candidate that was created for a rotation and is no longer needed. Best effort.</summary>
    void DeleteKey(string kind);
}

/// <summary>
/// The KEK provider the secret store is built over, so the live store keeps working while a scope-key rotation is staged (the contract of
/// <see cref="IScopeKekRotationTarget.CreateCandidateAsync"/>). Wraps go to the active KEK. Unwraps are routed by KEK id to the active KEK or to a
/// staged candidate. The active KEK is the host's configured provider until a rotation was <c>activated</c> in the durable log: then it is the
/// provider of that candidate's kind, so a restart keeps using it. Open candidates in the log are reopened too, so a restart can read their
/// wraps before recovery runs. Only providers this router opened are ever disposed, never the host's own.
/// </summary>
internal sealed class ScopeKekRouter : IKekProvider, IScopeKekProviderSource, IDisposable
{
    private readonly IKekProvider _configured;
    private readonly string _configuredKind;
    private readonly IScopeKekOpener _opener;
    private readonly IRotationCandidateLog _log;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Lock _mutate = new();
    private volatile State? _state;

    public ScopeKekRouter(IKekProvider configured, string configuredKind, IScopeKekOpener opener, IRotationCandidateLog log)
    {
        _configured = configured;
        _configuredKind = configuredKind;
        _opener = opener;
        _log = log;
    }

    /// <inheritdoc />
    public IKekProvider Provider => this;

    /// <inheritdoc />
    /// <remarks>The store reads this before it wraps, and it must be the durable active KEK, so the first read loads the state (blocking once).</remarks>
    public string KekId => ActiveEntry.Provider.KekId;

    /// <summary>The active KEK. Loads the durable state on first use.</summary>
    public IKekProvider Active => ActiveEntry.Provider;

    /// <summary>The provider kind of the active KEK.</summary>
    public string ActiveKind => ActiveEntry.Kind;

    /// <summary>The staged candidate, or null.</summary>
    public IKekProvider? Candidate => EnsureLoadedBlocking().Candidate?.Provider;

    private Entry ActiveEntry => EnsureLoadedBlocking().Active;

    /// <inheritdoc />
    public async ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        var state = await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        return await state.Active.Provider.WrapAsync(dek, associatedData, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        var state = await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (string.Equals(keyId, state.Active.Provider.KekId, StringComparison.Ordinal))
        {
            return await state.Active.Provider.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken).ConfigureAwait(false);
        }

        if (state.Candidate is { } candidate && string.Equals(keyId, candidate.Provider.KekId, StringComparison.Ordinal))
        {
            return await candidate.Provider.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken).ConfigureAwait(false);
        }

        throw new KekUnwrapException("The wrapped key was sealed under a KEK this provider does not hold.");
    }

    /// <summary>Makes wraps under <paramref name="provider"/> openable. The active KEK is untouched.</summary>
    public void Stage(string kind, IKekProvider provider)
    {
        var state = EnsureLoadedBlocking();
        lock (_mutate)
        {
            _state = state with { Candidate = new Entry(kind, provider, Owned: true) };
        }
    }

    /// <summary>The kind of a provider this router holds, or null.</summary>
    public string? KindOf(IKekProvider provider)
    {
        var state = EnsureLoadedBlocking();
        return ReferenceEquals(state.Candidate?.Provider, provider) ? state.Candidate!.Kind
            : ReferenceEquals(state.Active.Provider, provider) ? state.Active.Kind
            : null;
    }

    /// <summary>The candidate becomes the active KEK and the old one stops opening anything.</summary>
    public void Promote(IKekProvider candidate)
    {
        var state = EnsureLoadedBlocking();
        lock (_mutate)
        {
            if (state.Candidate is not { } staged || !ReferenceEquals(staged.Provider, candidate))
            {
                throw new InvalidOperationException("That KEK is not the staged candidate.");
            }

            _state = new State(staged, null);
            if (state.Active.Owned)
            {
                (state.Active.Provider as IDisposable)?.Dispose();
            }
        }
    }

    /// <summary>Forgets the staged candidate. Returns its kind when it was ours to dispose, so the caller can remove its key file.</summary>
    public string? Unstage(IKekProvider candidate)
    {
        var state = EnsureLoadedBlocking();
        lock (_mutate)
        {
            if (state.Candidate is not { } staged || !ReferenceEquals(staged.Provider, candidate))
            {
                return null;
            }

            _state = state with { Candidate = null };
            (staged.Provider as IDisposable)?.Dispose();
            return staged.Kind;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _loadGate.Dispose();

    private State EnsureLoadedBlocking() => _state ?? Task.Run(() => EnsureLoadedAsync(CancellationToken.None)).GetAwaiter().GetResult();

    private async Task<State> EnsureLoadedAsync(CancellationToken ct)
    {
        if (_state is { } loaded)
        {
            return loaded;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state is { } again)
            {
                return again;
            }

            var active = new Entry(_configuredKind, _configured, Owned: false);
            var activated = await _log.GetLatestActivatedAsync(RotationClassNames.SecretScopeKey, ct).ConfigureAwait(false);
            if (activated?.Detail is { } kind && !string.Equals(kind, _configuredKind, StringComparison.Ordinal))
            {
                active = new Entry(kind, _opener.Open(kind, create: false), Owned: true);
            }

            Entry? candidate = null;
            foreach (var row in await _log.ListOpenAsync(RotationClassNames.SecretScopeKey, ct).ConfigureAwait(false))
            {
                if (row.Detail is { } candidateKind && !string.Equals(candidateKind, active.Kind, StringComparison.Ordinal))
                {
                    try
                    {
                        candidate = new Entry(candidateKind, _opener.Open(candidateKind, create: false), Owned: true);
                    }
                    catch (Exception e) when (e is KekMissingException or InvalidOperationException or NotSupportedException)
                    {
                        // Recovery reports a candidate that cannot be reopened (no key file, or its provider module is not installed);
                        // the active KEK still opens everything it wrapped.
                    }

                    break;
                }
            }

            var state = new State(active, candidate);
            _state = state;
            return state;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private sealed record State(Entry Active, Entry? Candidate);

    private sealed record Entry(string Kind, IKekProvider Provider, bool Owned);
}
