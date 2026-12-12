using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bazaar.Server.DeviceEnrolment.Tpm;

/// <summary>
/// Verifies the TPM attestation of a Windows approval key (doc 32 section 5b, "Windows TPM approval-key attestation", PROPOSED and not
/// verified on hardware). The list is <c>[certInfo, pubArea, signature, AIK certificate, intermediates...]</c>. Every check fails closed
/// and answers "not verified"; hostile input never throws. With no trust roots every attestation is refused. Only Windows devices pass.
/// </summary>
public sealed class TpmApprovalKeyAttestor(IReadOnlyList<X509Certificate2> trustRoots, TimeProvider? time = null, IReadOnlyList<X509Certificate2>? linuxTrustRoots = null) : IApprovalKeyAttestor
{
    private const string _aikEku = "2.23.133.8.3";
    private const int _maxChain = 8;
    private static readonly byte[] _tpm2ToolsQualifier = [0x00, 0xFF, 0x55, 0xAA];
    private static readonly ApprovalKeyAttestationResult _refused = new(Verified: false, HardwareBacked: false, UserAuthPerUse: false);
    private static readonly ApprovalKeyAttestationResult _ok = new(Verified: true, HardwareBacked: true, UserAuthPerUse: false);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<ApprovalKeyAttestationResult> VerifyAsync(DeviceClass deviceClass, byte[] approvalPublicKeySpki, IReadOnlyList<byte[]> attestation, CancellationToken ct = default)
    {
        try
        {
            return Task.FromResult(Verify(deviceClass, approvalPublicKeySpki, attestation) ? _ok : _refused);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or InvalidOperationException or FormatException)
        {
            return Task.FromResult(_refused);
        }
    }

    private bool Verify(DeviceClass deviceClass, byte[]? spki, IReadOnlyList<byte[]>? attestation)
    {
        var roots = deviceClass switch
        {
            DeviceClass.Windows => trustRoots,
            DeviceClass.Linux => linuxTrustRoots ?? [],
            _ => [],
        };
        if (roots.Count == 0 || spki is not { Length: > 0 }
            || attestation is not { Count: >= 4 and <= _maxChain } || attestation.Any(a => a is null))
        {
            return false;
        }

        var certInfo = TpmCertifyInfo.Parse(attestation[0]);
        var pub = TpmPublicArea.Parse(attestation[1]);
        if (certInfo is null || pub is null || !KeyMatches(pub, spki) || !AttributesOk(pub.ObjectAttributes)
            || pub.NameAlg != TpmPublicArea.AlgSha256)
        {
            return false;
        }

        // extraData binds the statement to this key; the enrolment nonce is bound by the credential challenge (doc 32 5b step 2).
        // tpm2-tools 5.6 `tpm2_certify` cannot set the qualifying data and always writes 00 FF 55 AA, so a Linux statement may carry that
        // constant instead; the attested name above already binds the statement to this exact key.
        if (!CryptographicOperations.FixedTimeEquals(certInfo.ExtraData, SHA256.HashData(spki))
            && !(deviceClass == DeviceClass.Linux && CryptographicOperations.FixedTimeEquals(certInfo.ExtraData, _tpm2ToolsQualifier)))
        {
            return false;
        }

        var expectedName = new byte[34];
        expectedName[0] = 0x00;
        expectedName[1] = 0x0B;
        SHA256.HashData(attestation[1], expectedName.AsSpan(2));
        if (!CryptographicOperations.FixedTimeEquals(certInfo.AttestedName, expectedName))
        {
            return false;
        }

        using var aik = X509CertificateLoader.LoadCertificate(attestation[3]);
        return AikOk(aik) && SignatureOk(aik, attestation[0], attestation[2]) && ChainOk(aik, attestation.Skip(4), roots);
    }

    private static bool KeyMatches(TpmPublicArea pub, byte[] spki)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        var p = key.ExportParameters(false);
        return p.Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value
            && p.Q.X is { } x && p.Q.Y is { } y
            && CryptographicOperations.FixedTimeEquals(x, pub.X) && CryptographicOperations.FixedTimeEquals(y, pub.Y);
    }

    private static bool AttributesOk(uint a)
    {
        const uint required = TpmPublicArea.FixedTpm | TpmPublicArea.FixedParent | TpmPublicArea.SensitiveDataOrigin | TpmPublicArea.Sign;
        return (a & required) == required && (a & (TpmPublicArea.Restricted | TpmPublicArea.Decrypt)) == 0;
    }

    private static bool AikOk(X509Certificate2 aik)
    {
        var isCa = aik.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority);
        var eku = aik.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.OfType<System.Security.Cryptography.Oid>().Any(o => o.Value == _aikEku));
        return !isCa && eku;
    }

    private static bool SignatureOk(X509Certificate2 aik, byte[] certInfo, byte[] signature)
    {
        if (aik.GetRSAPublicKey() is { } rsa)
        {
            return rsa.VerifyData(certInfo, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        return aik.GetECDsaPublicKey() is { } ec && ec.VerifyData(certInfo, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private bool ChainOk(X509Certificate2 aik, IEnumerable<byte[]> intermediates, IReadOnlyList<X509Certificate2> roots)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = _time.GetUtcNow().UtcDateTime;
        foreach (var root in roots)
        {
            chain.ChainPolicy.CustomTrustStore.Add(root);
        }

        var loaded = new List<X509Certificate2>();
        try
        {
            foreach (var der in intermediates)
            {
                var c = X509CertificateLoader.LoadCertificate(der);
                loaded.Add(c);
                chain.ChainPolicy.ExtraStore.Add(c);
            }

            return chain.Build(aik);
        }
        finally
        {
            foreach (var c in loaded)
            {
                c.Dispose();
            }
        }
    }
}
