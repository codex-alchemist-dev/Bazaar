using Bazaar.DeviceApproval;

namespace Bazaar.Client.Android.Approvals;

/// <summary>
/// Creates the phone's approval key for enrolment (doc 32 section 5a and 5b step 2). The key lives in the Android Keystore, needs a
/// strong biometric on every use, and its public half goes out with the Keystore's key attestation chain, whose challenge is the
/// enrolment nonce so the attestation cannot be replayed from another run. A phone whose Keystore cannot make or attest the key
/// throws <see cref="ApprovalRefusedException"/>, so nothing is sent and no software key is ever offered. The server judges the chain
/// (<c>Bazaar.Server.DeviceEnrolment.Android</c>); a chain that only proves a software-backed key is refused there. UNVERIFIED on
/// device: this head cannot be built in CI.
/// </summary>
public sealed class AndroidApprovalKeyProvisioner : IApprovalKeyProvisioner
{
    /// <inheritdoc />
    public ValueTask<ProvisionedApprovalKey> ProvisionAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken)
    {
        try
        {
            var (spki, chain) = KeystoreDeviceApprovalSigner.CreateKeyForEnrolment(nonce.ToArray());
            return chain.Count == 0
                ? throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "The Keystore gave no attestation for the approval key.")
                : ValueTask.FromResult(new ProvisionedApprovalKey(spki, chain, KeystoreDeviceApprovalSigner.KeyAlias));
        }
        catch (Java.Lang.Exception exception)
        {
            // StrongBox or TEE missing, attestation unsupported, no secure lock screen: all mean no hardware key can be made here.
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "This phone cannot create an attested hardware key.", exception is null ? null : new InvalidOperationException(exception.Message));
        }
    }
}
