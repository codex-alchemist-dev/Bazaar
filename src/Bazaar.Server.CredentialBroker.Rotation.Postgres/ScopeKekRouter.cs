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
        // A provider that holds generations opens the id of any generation it holds (the active one, a within-kind candidate, retained ones).
        if (string.Equals(keyId, state.Active.Provider.KekId, StringComparison.Ordinal)
            || (state.Active.Provider is IVersionedKekProvider versioned && versioned.Generations.Any(g => string.Equals(g.KekId, keyId, StringComparison.Ordinal))))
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
            if (activated?.Detail is { } activatedDetail)
            {
                if (!ScopeRotationDetail.TryParse(activatedDetail, out var activatedKind, out var activatedGeneration))
                {
                    throw new InvalidOperationException("The recorded scope-key rotation activation names a KEK this build does not understand; the start is refused.");
                }

                if (!string.Equals(activatedKind, _configuredKind, StringComparison.Ordinal))
                {
                    active = new Entry(activatedKind, _opener.Open(activatedKind, create: false), Owned: true);
                }

                // A within-kind activation is recorded before the provider's pointer moves. If a crash fell between the two, finish the move: every
                // wrap is already under that generation (the record is written only after the test call passed), and the provider still holds it as a candidate.
                if (activatedGeneration is { } generation && active.Provider is IVersionedKekProvider versioned
                    && versioned.Generations.Any(g => g.Generation == generation && g.State == KekGenerationState.Candidate))
                {
                    await versioned.ActivateAsync(generation, ct).ConfigureAwait(false);
                }
            }

            Entry? candidate = null;
            foreach (var row in await _log.ListOpenAsync(RotationClassNames.SecretScopeKey, ct).ConfigureAwait(false))
            {
                // A within-kind candidate is a generation the active provider holds itself; there is nothing for the router to open.
                if (row.Detail is { } candidateDetail && ScopeRotationDetail.TryParse(candidateDetail, out var candidateKind, out var candidateGeneration)
                    && candidateGeneration is null && !string.Equals(candidateKind, active.Kind, StringComparison.Ordinal))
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

/// <summary>
/// The note the candidate log keeps for a <c>secret-scope-key</c> candidate (<see cref="IScopeKekRotationTarget.DescribeCandidate"/>). A move to a KEK of another
/// kind is the kind alone (<c>dpapi</c>, the form every earlier release wrote). A move to another generation of the same kind is <c>&lt;kind&gt;#g&lt;N&gt;</c>
/// (doc 14, "Versioned KEK ids"). Never key material.
/// </summary>
internal static class ScopeRotationDetail
{
    public static string Format(string kind, int generation) => kind + "#g" + generation.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Splits a note into its kind and, for a within-kind move, the generation. False for a note that is neither form.</summary>
    public static bool TryParse(string detail, out string kind, out int? generation)
    {
        generation = null;
        kind = detail;
        var cut = detail.IndexOf("#g", StringComparison.Ordinal);
        if (cut < 0)
        {
            return detail.Length > 0;
        }

        kind = detail[..cut];
        if (kind.Length == 0 || detail.Length == cut + 2 || detail[cut + 2] == '0' || !int.TryParse(detail.AsSpan(cut + 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number < 2)
        {
            return false;
        }

        generation = number;
        return true;
    }
}
