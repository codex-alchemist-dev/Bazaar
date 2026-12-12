using System.Security.Cryptography;

namespace Bazaar.DeviceApproval.Linux;

/// <summary>
/// Signs approvals with the ECDSA P-256 key held in the TPM 2.0, through <c>tpm2_sign</c> (doc 32 section 5a.2). The private half never
/// leaves the TPM and nothing falls back to a software key: a missing tool, TPM or key is <see cref="ApprovalRefusal.NoTpm"/>, and a
/// key that is not a TPM-resident P-256 signing key is <see cref="ApprovalRefusal.SoftwareKey"/>. The signature is checked against the
/// key's public half before it is returned, so a damaged tool output is never passed on. Neither payload nor signature is logged.
/// </summary>
public sealed class TpmApprovalSigner(ITpmToolRunner runner, TpmApprovalOptions? options = null) : IApprovalSigner
{
    private readonly TpmApprovalOptions _options = options ?? new TpmApprovalOptions();

    /// <inheritdoc />
    public ApprovalKeyCustody Custody => ApprovalKeyCustody.Tpm;

    /// <summary>True when a valid approval key is at the handle. Reads only; never creates a key.</summary>
    public static bool KeyExists(ITpmToolRunner runner, TpmApprovalOptions options)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            return TpmApprovalKey.ReadAsync(runner, options, CancellationToken.None).GetAwaiter().GetResult() is not null;
        }
        catch (ApprovalRefusedException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<ApprovalSignature> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var spki = await TpmApprovalKey.ReadAsync(runner, _options, cancellationToken).ConfigureAwait(false)
            ?? throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "No approval key is in the TPM at the approval handle.");

        using var temp = new PrivateTempDirectory();
        var messagePath = Path.Combine(temp.Path, "message.bin");
        var signaturePath = Path.Combine(temp.Path, "signature.der");
        await File.WriteAllBytesAsync(messagePath, payload.ToArray(), cancellationToken).ConfigureAwait(false);

        TpmToolResult result;
        try
        {
            result = await runner.RunAsync(
                "tpm2_sign", ["-c", _options.Handle, "-g", "sha256", "-s", "ecdsa", "-f", "plain", "-o", signaturePath, messagePath], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or TimeoutException)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "The TPM did not sign.", e);
        }

        if (result.ExitCode != 0)
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "The TPM refused to sign.");
        }

        var der = await File.ReadAllBytesAsync(signaturePath, cancellationToken).ConfigureAwait(false);
        var signature = TpmApprovalKey.DerToP1363(der);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        if (!key.VerifyData(payload.Span, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            throw new ApprovalRefusedException(ApprovalRefusal.NoTpm, "The TPM signature did not verify against its own public key.");
        }

        return new ApprovalSignature(signature, _options.Handle, ApprovalKeyCustody.Tpm);
    }
}
