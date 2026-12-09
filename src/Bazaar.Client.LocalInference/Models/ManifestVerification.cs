namespace Bazaar.Client.LocalInference.Models;

/// <summary>Install and resolve policy for manifests. When <see cref="RequireSignature"/> is set, an unsigned manifest is rejected.</summary>
public sealed record ManifestPolicy(bool RequireSignature);

/// <summary>
/// Checks a manifest's detached signature. <see cref="EcdsaManifestVerifier"/> is the real implementation (doc 31,
/// Questions 6). A signature that does not verify is always rejected.
/// </summary>
public interface IManifestVerifier
{
    bool Verify(ModelManifest manifest, string signature);
}

/// <summary>
/// Verifier for hosts with no trust root configured. It rejects every signature, so a signed manifest cannot be
/// accepted by accident.
/// </summary>
public sealed class FailClosedManifestVerifier : IManifestVerifier
{
    public static FailClosedManifestVerifier Instance { get; } = new();

    public bool Verify(ModelManifest manifest, string signature) => false;
}
