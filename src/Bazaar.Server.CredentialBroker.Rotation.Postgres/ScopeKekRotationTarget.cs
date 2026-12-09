using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// The host's <see cref="IScopeKekRotationTarget"/> over the KEK providers (doc 48 section 10). Two ways to rotate:
/// <list type="bullet">
/// <item><b>Within one kind (the default when the provider supports it).</b> A provider that holds a keyset (<see cref="IVersionedKekProvider"/>:
/// <c>file</c>, <c>dpapi</c>, <c>tpm</c>) creates generation N+1 of its own KEK as a candidate (<c>file-kek-v1.g2</c>), openable but not active; the re-wrap
/// moves the scope keys to it; activation moves the provider's active pointer in one atomic step; generation N is retained (doc 14, "Versioned KEK ids").
/// Deleting it is <see cref="KekGenerationRetirement"/>'s job, after the retention period and when no wrap names it. The candidate log note is
/// <c>&lt;kind&gt;#g&lt;N&gt;</c>.</item>
/// <item><b>To another kind.</b> With <c>Bazaar:CredentialBroker:Rotation:secret-scope-key:CandidateKekProvider</c> set to a kind other than the active one,
/// the scope keys move to a new key file of that kind (as before generations existed). A kind whose key file already exists is refused (an old key is
/// not reused as a new one). The old key file is left for the operator to remove.</item>
/// </list>
/// While a candidate is staged the <see cref="ScopeKekRouter"/> that the secret store uses opens wraps under both KEKs. Activation is durable through the
/// candidate log, which the router reads at start. The host's own KEK (used by other stores) is untouched by a cross-kind move; a within-kind activation moves
/// the provider's pointer, so other stores' new wraps use the new generation and their old wraps keep opening from the retained one until they are re-wrapped.
/// </summary>
internal sealed class ScopeKekRotationTarget(ScopeKekRouter router, IScopeKekOpener opener, string? candidateKind, IKekAuditSink? audit = null) : IScopeKekRotationTarget
{
    /// <summary>Audit kind written when a within-kind generation becomes active.</summary>
    public const string GenerationActivatedAuditKind = "identity.kek.generation.activated";

    /// <inheritdoc />
    public IKekProvider Active =>
        // A within-kind rotation needs the active KEK under a stable id (the provider's own KekId moves on activation).
        router.Active is IVersionedKekProvider { CanCreateGenerations: true } versioned ? versioned.GetGeneration(versioned.ActiveGeneration) : router.Active;

    /// <inheritdoc />
    public async Task<IKekProvider> CreateCandidateAsync(CancellationToken ct)
    {
        if (router.Candidate is not null)
        {
            throw new InvalidOperationException("A scope-key rotation candidate is already staged.");
        }

        if (candidateKind is null || string.Equals(candidateKind, router.ActiveKind, StringComparison.Ordinal))
        {
            if (router.Active is IVersionedKekProvider { CanCreateGenerations: true } versioned)
            {
                return await versioned.CreateCandidateGenerationAsync(ct).ConfigureAwait(false);
            }

            throw new InvalidOperationException(
                candidateKind is null
                    ? $"The active KEK provider kind '{router.ActiveKind}' does not hold generations, so set CandidateKekProvider to another kind to rotate."
                    : $"The candidate KEK provider kind '{candidateKind}' is the active one and that provider does not hold generations; set CandidateKekProvider to another kind.");
        }

        if (opener.KeyExists(candidateKind))
        {
            throw new InvalidOperationException(
                $"A key file for KEK provider kind '{candidateKind}' already exists; it is not reused as a new key. Remove the retired key file first.");
        }

        var provider = opener.Open(candidateKind, create: true);
        router.Stage(candidateKind, provider);
        return provider;
    }

    /// <inheritdoc />
    public async Task ActivateAsync(IKekProvider candidate, CancellationToken ct)
    {
        if (WithinKind(candidate) is { } generation)
        {
            var versioned = (IVersionedKekProvider)router.Active;
            if (versioned.ActiveGeneration == generation.Number)
            {
                return; // Already moved (a recovery that finds the pointer done).
            }

            var previous = versioned.Generations.First(g => g.Generation == versioned.ActiveGeneration);
            await versioned.ActivateAsync(generation.Number, ct).ConfigureAwait(false);
            if (audit is not null)
            {
                var node = new System.Text.Json.Nodes.JsonObject
                {
                    ["from"] = previous.KekId,
                    ["to"] = candidate.KekId,
                    ["note"] = "A build that predates versioned KEK ids refuses wraps made under this generation; re-wrap them under generation 1 before downgrading.",
                };
                await audit.RecordAsync(GenerationActivatedAuditKind, node.ToJsonString(), ct).ConfigureAwait(false);
            }

            return;
        }

        router.Promote(candidate);
    }

    /// <inheritdoc />
    public async Task AbandonAsync(IKekProvider candidate, CancellationToken ct)
    {
        if (WithinKind(candidate) is { } generation)
        {
            // Only called when no wrap is left under the candidate. An activated generation is not a candidate any more and stays.
            var versioned = (IVersionedKekProvider)router.Active;
            if (versioned.Generations.Any(g => g.Generation == generation.Number && g.State == KekGenerationState.Candidate))
            {
                await versioned.DiscardCandidateAsync(generation.Number, ct).ConfigureAwait(false);
            }

            return;
        }

        // Only called when no wrap is left under the candidate, so its key file (created for this rotation) is no longer needed.
        if (router.Unstage(candidate) is { } kind)
        {
            opener.DeleteKey(kind);
        }
    }

    /// <inheritdoc />
    public string DescribeCandidate(IKekProvider candidate) =>
        WithinKind(candidate) is { } generation
            ? ScopeRotationDetail.Format(router.ActiveKind, generation.Number)
            : router.KindOf(candidate) ?? throw new InvalidOperationException("That KEK is not held by this rotation target.");

    /// <inheritdoc />
    public Task<IKekProvider?> OpenStagedCandidateAsync(string description, CancellationToken ct)
    {
        if (!ScopeRotationDetail.TryParse(description, out var kind, out var number))
        {
            return Task.FromResult<IKekProvider?>(null);
        }

        if (number is { } generation)
        {
            // The candidate generation lives in the active provider's keyset on disk, so a restart finds it there. A generation that is gone (rolled
            // back before the crash) or not of this kind cannot be reopened; the record stays and the old KEK stays active.
            if (string.Equals(kind, router.ActiveKind, StringComparison.Ordinal) && router.Active is IVersionedKekProvider versioned
                && versioned.Generations.Any(g => g.Generation == generation && g.State is KekGenerationState.Candidate or KekGenerationState.Active))
            {
                return Task.FromResult<IKekProvider?>(versioned.GetGeneration(generation));
            }

            return Task.FromResult<IKekProvider?>(null);
        }

        if (!HostScopeKekOpener.IsSupportedKind(description))
        {
            return Task.FromResult<IKekProvider?>(null);
        }

        if (router.Candidate is { } staged && string.Equals(router.KindOf(staged), description, StringComparison.Ordinal))
        {
            return Task.FromResult<IKekProvider?>(staged);
        }

        try
        {
            var provider = opener.Open(description, create: false);
            router.Stage(description, provider);
            return Task.FromResult<IKekProvider?>(provider);
        }
        catch (Exception e) when (e is KekMissingException or InvalidOperationException)
        {
            // No key file, or the provider module of that kind is not installed on this host.
            return Task.FromResult<IKekProvider?>(null);
        }
    }

    /// <summary>The generation a provider view names when it belongs to the active provider's own keyset; null for a candidate of another kind.</summary>
    private (int Number, string Id)? WithinKind(IKekProvider candidate)
    {
        if (router.Active is not IVersionedKekProvider { CanCreateGenerations: true } versioned || router.KindOf(candidate) is not null)
        {
            return null;
        }

        return KekIdGrammar.TryParse(candidate.KekId, out var baseId, out var number)
            && string.Equals(baseId, versioned.BaseKekId, StringComparison.Ordinal)
            && versioned.Generations.Any(g => g.Generation == number)
            ? (number, candidate.KekId)
            : null;
    }
}
