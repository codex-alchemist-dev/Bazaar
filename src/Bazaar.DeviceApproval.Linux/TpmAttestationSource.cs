using System.Security.Cryptography.X509Certificates;

namespace Bazaar.DeviceApproval.Linux;

/// <summary>Where the attestation identity key (AIK) of this machine lives (doc 32 section 5a.2, "Linux TPM attestation").</summary>
/// <param name="AikHandle">The persistent handle of a restricted P-256 signing key in the TPM, as <c>0x</c> and eight hex digits.</param>
/// <param name="AikCertificatePath">The AIK certificate (DER or PEM) issued by the operator's enrolment CA, whose root the server trusts.</param>
/// <param name="IntermediatePaths">Intermediate certificates (DER or PEM) between the AIK certificate and that root, in order.</param>
public sealed record TpmAttestationOptions(string AikHandle, string AikCertificatePath, IReadOnlyList<string>? IntermediatePaths = null)
{
    /// <summary>
    /// Reads <c>BAZAAR_APPROVAL_AIK_HANDLE</c>, <c>BAZAAR_APPROVAL_AIK_CERT</c> and <c>BAZAAR_APPROVAL_AIK_CHAIN</c> (paths separated by <c>:</c>).
    /// Null unless the handle is valid and a certificate path is set, so a half-configured machine attests nothing.
    /// </summary>
    public static TpmAttestationOptions? FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var handle = environment("BAZAAR_APPROVAL_AIK_HANDLE");
        var cert = environment("BAZAAR_APPROVAL_AIK_CERT");
        if (!TpmApprovalOptions.IsValidHandle(handle) || string.IsNullOrWhiteSpace(cert))
        {
            return null;
        }

        var chain = (environment("BAZAAR_APPROVAL_AIK_CHAIN") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new TpmAttestationOptions(handle!, cert, chain);
    }
}

/// <summary>
/// Builds the <c>tpm</c> statement list of doc 32 section 5b for a Linux approval key: <c>[certInfo, pubArea, signature, AIK
/// certificate, intermediates...]</c>. <c>tpm2_certify</c> makes the first and third entries with the AIK, <c>tpm2_readpublic</c> the second.
/// Nothing is made up: any failed step returns an empty list, which the server refuses.
/// </summary>
public sealed class TpmAttestationSource(ITpmToolRunner runner, TpmApprovalOptions options, TpmAttestationOptions? attestation) : IApprovalKeyAttestationSource
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<byte[]>> AttestAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken)
    {
        if (attestation is null || !TpmApprovalOptions.IsValidHandle(attestation.AikHandle) || !TpmApprovalOptions.IsValidHandle(options.Handle))
        {
            return [];
        }

        try
        {
            var certificates = LoadCertificates(attestation);
            using var temp = new PrivateTempDirectory();
            string P(string name) => Path.Combine(temp.Path, name);
            var certify = await runner.RunAsync(
                "tpm2_certify", ["-C", attestation.AikHandle, "-c", options.Handle, "-g", "sha256", "-o", P("attest.bin"), "-s", P("sig.bin"), "-f", "plain"],
                cancellationToken).ConfigureAwait(false);
            var read = certify.ExitCode == 0
                ? await runner.RunAsync("tpm2_readpublic", ["-c", options.Handle, "-o", P("pub.bin")], cancellationToken).ConfigureAwait(false)
                : null;
            if (read is not { ExitCode: 0 })
            {
                return [];
            }

            var certInfo = await File.ReadAllBytesAsync(P("attest.bin"), cancellationToken).ConfigureAwait(false);
            var signature = await File.ReadAllBytesAsync(P("sig.bin"), cancellationToken).ConfigureAwait(false);
            var pub2b = await File.ReadAllBytesAsync(P("pub.bin"), cancellationToken).ConfigureAwait(false);

            // tpm2_readpublic writes a TPM2B_PUBLIC: a 16-bit length, then the TPMT_PUBLIC the statement names.
            if (pub2b.Length < 3 || ((pub2b[0] << 8) | pub2b[1]) != pub2b.Length - 2)
            {
                return [];
            }

            return [certInfo, pub2b[2..], signature, .. certificates];
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or TimeoutException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<byte[]> LoadCertificates(TpmAttestationOptions o)
    {
        var list = new List<byte[]>();
        foreach (var path in new[] { o.AikCertificatePath }.Concat(o.IntermediatePaths ?? []))
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(path);
            list.Add(cert.RawData);
        }

        return list;
    }
}
