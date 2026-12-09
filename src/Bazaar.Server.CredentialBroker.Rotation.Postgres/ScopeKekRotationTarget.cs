using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// The host's <see cref="IScopeKekRotationTarget"/> over the KEK providers (doc 48 section 10). A KEK id is fixed per provider kind
/// (<c>file-kek-v1</c>, <c>dpapi-kek-v1</c>, <c>tpm-kek-v1</c>), so a rotation moves the scope keys to a KEK of a <i>different kind</i>, named by the
/// operator setting <c>Bazaar:CredentialBroker:Rotation:secret-scope-key:CandidateKekProvider</c>; the candidate is a new key file of that kind.
/// A kind whose key file already exists is refused (an old key is not reused as a new one). While a candidate is staged the
/// <see cref="ScopeKekRouter"/> that the secret store uses opens wraps under both KEKs. Activation is durable through the candidate log, which
/// the router reads at start. The old key file is left for the operator to remove; the host's own KEK (used by other stores) is untouched.
/// </summary>
internal sealed class ScopeKekRotationTarget(ScopeKekRouter router, IScopeKekOpener opener, string candidateKind) : IScopeKekRotationTarget
{
    /// <inheritdoc />
    public IKekProvider Active => router.Active;

    /// <inheritdoc />
    public Task<IKekProvider> CreateCandidateAsync(CancellationToken ct)
    {
        if (router.Candidate is not null)
        {
            throw new InvalidOperationException("A scope-key rotation candidate is already staged.");
        }

        if (string.Equals(candidateKind, router.ActiveKind, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The candidate KEK provider kind '{candidateKind}' is the active one; a KEK id is fixed per kind, so set CandidateKekProvider to another kind.");
        }

        if (opener.KeyExists(candidateKind))
        {
            throw new InvalidOperationException(
                $"A key file for KEK provider kind '{candidateKind}' already exists; it is not reused as a new key. Remove the retired key file first.");
        }

        var provider = opener.Open(candidateKind, create: true);
        router.Stage(candidateKind, provider);
        return Task.FromResult(provider);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IKekProvider candidate, CancellationToken ct)
    {
        router.Promote(candidate);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AbandonAsync(IKekProvider candidate, CancellationToken ct)
    {
        // Only called when no wrap is left under the candidate, so its key file (created for this rotation) is no longer needed.
        if (router.Unstage(candidate) is { } kind)
        {
            opener.DeleteKey(kind);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public string DescribeCandidate(IKekProvider candidate) =>
        router.KindOf(candidate) ?? throw new InvalidOperationException("That KEK is not held by this rotation target.");

    /// <inheritdoc />
    public Task<IKekProvider?> OpenStagedCandidateAsync(string description, CancellationToken ct)
    {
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
}
