using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>Wire names of the signing algorithms (doc 77 section 7, doc 76 section 6.3).</summary>
public static class SigningNames
{
    /// <summary>The name written in <c>status.json.sig</c>.</summary>
    public static string Algorithm(SigningAlgorithm algorithm) => algorithm switch
    {
        SigningAlgorithm.EcdsaP256Sha256 => "ecdsa-p256-sha256",
        SigningAlgorithm.Ed25519 => "ed25519",
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };
}

/// <summary>Creates a consumer's key on first use, as ECDSA P-256 (audited by the service). A concurrent create is not an error.</summary>
internal static class SigningBootstrap
{
    public static async ValueTask EnsureAsync(ISigningKeyService keys, string purpose, string actor, CancellationToken ct)
    {
        try
        {
            await keys.GetPublicKeyAsync(purpose, actor, ct).ConfigureAwait(false);
        }
        catch (SigningKeyException ex) when (ex.Reason == SigningFailure.NoSuchKey)
        {
            try
            {
                await keys.CreateAsync(purpose, SigningAlgorithm.EcdsaP256Sha256, actor, ct).ConfigureAwait(false);
            }
            catch (SigningKeyException ex2) when (ex2.Reason == SigningFailure.AlreadyExists)
            {
                // Another caller created it first.
            }
        }
    }
}
