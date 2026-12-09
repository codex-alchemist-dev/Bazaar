using System.Text.RegularExpressions;
using Bazaar.Approvals;
using Bazaar.Install.Abstractions;

namespace Bazaar.Install.OwnerApproval;

/// <summary>
/// Checks a stored module approval against the owner device key registry (doc 48 section 1, doc 32 section 5a). It is the
/// production <see cref="IOwnerApprovalVerifier"/>: it finds the device key the row names, refuses an unknown or revoked key,
/// and verifies the ECDSA P-256 signature over the approval form with the same primitive the owner-signature check uses.
/// The form carries no nonce and no expiry, because a stored approval is verified again at every install and start; the
/// single-use payload of doc 32 section 5a is for actions, not for stored approvals.
/// </summary>
public sealed partial class OwnerKeyApprovalVerifier(IOwnerKeyRegistry keys) : IOwnerApprovalVerifier
{
    private readonly IOwnerKeyRegistry _keys = keys ?? throw new ArgumentNullException(nameof(keys));

    /// <summary>The device key id shape the registry accepts (doc 32 section 5a).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,128}\z")]
    private static partial Regex DeviceIdPattern();

    /// <summary>
    /// Returns true only when <paramref name="signature"/> is a valid owner signature over exactly <paramref name="approvalForm"/>.
    /// The registry is async and this interface is sync, so the lookup blocks. That is acceptable only because the install and
    /// start gates call it, not a request path, and the registry is an in-memory or local-store lookup. The method never throws:
    /// any registry or crypto error is a refusal.
    /// </summary>
    public bool Verify(ReadOnlySpan<byte> approvalForm, OwnerApprovalSignature signature)
    {
        if (signature is null
            || signature.Signature is null
            || signature.Signature.Length == 0
            || signature.SignerKeyId is null
            || !DeviceIdPattern().IsMatch(signature.SignerKeyId)
            || approvalForm.IsEmpty)
        {
            return false;
        }

        try
        {
            var key = _keys.FindAsync(signature.SignerKeyId, CancellationToken.None).GetAwaiter().GetResult();
            if (key is null || key.Revoked || key.PublicKeySpki is null)
            {
                return false;
            }

            return OwnerSignatureCrypto.Verify(key.PublicKeySpki, approvalForm.ToArray(), signature.Signature);
        }
        catch (Exception)
        {
            // Fail closed: a registry outage or a malformed key is a refused approval, never an exception into the gate.
            return false;
        }
    }
}
