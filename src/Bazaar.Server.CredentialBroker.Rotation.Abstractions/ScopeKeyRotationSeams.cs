using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// The host's custody of the key that wraps the secret store's scope data keys (the KEK). The <c>secret-scope-key</c> rotation class
/// needs to stage a new KEK without activating it. The host implements this over its KEK provider; with no implementation the class is
/// not registered and never offered (doc 48 section 10).
/// </summary>
public interface IScopeKekRotationTarget
{
    /// <summary>The KEK that wraps new scope keys now. It is untouched until <see cref="ActivateAsync"/>.</summary>
    IKekProvider Active { get; }

    /// <summary>
    /// Creates a new KEK and returns a provider for it, with a different <see cref="IKekProvider.KekId"/>. The new KEK must stay inactive
    /// for new wraps, and the store must be able to open wraps made under it (and under <see cref="Active"/>) until the rotation ends.
    /// </summary>
    Task<IKekProvider> CreateCandidateAsync(CancellationToken ct);

    /// <summary>Makes the candidate the active KEK and retires the old one. Called only after the test call passed.</summary>
    Task ActivateAsync(IKekProvider candidate, CancellationToken ct);

    /// <summary>Drops a candidate that is no longer needed. The active KEK is untouched.</summary>
    Task AbandonAsync(IKekProvider candidate, CancellationToken ct);

    /// <summary>A short secret-free note that lets <see cref="OpenStagedCandidateAsync"/> find the candidate again after a restart (for example its provider kind). Never key material.</summary>
    string DescribeCandidate(IKekProvider candidate);

    /// <summary>
    /// Reopens a candidate created before a restart, from the note <see cref="DescribeCandidate"/> returned, and makes the store able to open
    /// wraps under it again. Returns null when it cannot be opened (the caller then leaves the candidate recorded and reports it).
    /// </summary>
    Task<IKekProvider?> OpenStagedCandidateAsync(string description, CancellationToken ct);
}

/// <summary>
/// The KEK provider the secret store must use while the <c>secret-scope-key</c> class is present. It wraps new scope keys under the active
/// KEK and opens wraps under the active KEK and under a staged candidate, so the live store keeps working while a rotation is staged
/// (the contract of <see cref="IScopeKekRotationTarget.CreateCandidateAsync"/>). A host that registers a target registers this too.
/// </summary>
public interface IScopeKekProviderSource
{
    /// <summary>The provider the secret store is built over.</summary>
    IKekProvider Provider { get; }
}

/// <summary>Gives the test call one stored secret version per scope, so it can prove the new wrap opens real data.</summary>
public interface IScopeSecretSampleSource
{
    /// <summary>One stored secret version of the scope, or null when the scope holds no secret.</summary>
    Task<SecretRecord?> GetSampleAsync(string scopeKey, CancellationToken ct);
}
