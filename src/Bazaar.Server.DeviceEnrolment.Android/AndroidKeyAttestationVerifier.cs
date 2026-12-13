using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bazaar.Server.DeviceEnrolment.Android;

/// <summary>
/// Verifies the Android Keystore key attestation of an approval key (doc 32 section 5b, "Android key attestation", PROPOSED). The list is the
/// Keystore certificate chain in DER, leaf first. Every check fails closed and answers "not verified"; hostile input never throws. With no
/// trust roots every attestation is refused, and only Android devices are judged here.
/// <list type="number">
/// <item>The chain builds to an operator-supplied root (Google's hardware attestation roots, an OEM root, or a private test root) at the server clock, with no revocation fetch; the leaf is not a CA and its public key is the approval key.</item>
/// <item>The leaf carries the key description extension (<c>1.3.6.1.4.1.11129.2.1.17</c>) with a non-empty attestation challenge (the enrolment nonce; the credential challenge already binds nonce, key and device) and both security levels at least <c>TrustedEnvironment</c>, so a software-only key is refused.</item>
/// <item>The hardware-enforced list says: purpose includes sign, algorithm EC, key size 256, digest includes SHA-256, origin generated (not imported), and a user is required on every use: <c>noAuthRequired</c> absent, an authenticator type that is fingerprint and/or face only (no password bit), and a timeout of zero or none. <c>UserAuthPerUse</c> is true only then.</item>
/// <item>With <see cref="AndroidAttestationOptions.RequireVerifiedBoot"/> (default true) the root of trust reports a locked device with verified boot.</item>
/// </list>
/// </summary>
public sealed class AndroidKeyAttestationVerifier(IReadOnlyList<X509Certificate2> trustRoots, AndroidAttestationOptions? options = null, TimeProvider? time = null) : IApprovalKeyAttestor
{
    /// <summary>The key description extension of an attested leaf certificate.</summary>
    public const string KeyDescriptionOid = "1.3.6.1.4.1.11129.2.1.17";

    private const int _maxChain = 8;
    private const int _maxCertificate = 16 * 1024;
    private const int _teeOrBetter = 1;
    private static readonly ApprovalKeyAttestationResult _refused = new(Verified: false, HardwareBacked: false, UserAuthPerUse: false);
    private readonly AndroidAttestationOptions _options = options ?? new AndroidAttestationOptions();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<ApprovalKeyAttestationResult> VerifyAsync(DeviceClass deviceClass, byte[] approvalPublicKeySpki, IReadOnlyList<byte[]> attestation, CancellationToken ct = default)
    {
        try
        {
            return Task.FromResult(deviceClass == DeviceClass.Android ? Verify(approvalPublicKeySpki, attestation) : _refused);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or InvalidOperationException or FormatException or AsnContentException)
        {
            return Task.FromResult(_refused);
        }
    }

    private ApprovalKeyAttestationResult Verify(byte[]? spki, IReadOnlyList<byte[]>? attestation)
    {
        if (trustRoots.Count == 0 || spki is not { Length: > 0 }
            || attestation is not { Count: >= 1 and <= _maxChain } || attestation.Any(a => a is not { Length: > 0 and <= _maxCertificate }))
        {
            return _refused;
        }

        var loaded = new List<X509Certificate2>();
        try
        {
            foreach (var der in attestation)
            {
                loaded.Add(X509CertificateLoader.LoadCertificate(der));
            }

            var leaf = loaded[0];
            if (leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority)
                || !CryptographicOperations.FixedTimeEquals(leaf.PublicKey.ExportSubjectPublicKeyInfo(), spki)
                || !ChainOk(leaf, loaded.Skip(1)))
            {
                return _refused;
            }

            var extension = leaf.Extensions[KeyDescriptionOid];
            if (extension is null || KeyDescription.Parse(extension.RawData) is not { } description)
            {
                return _refused;
            }

            return Judge(description);
        }
        finally
        {
            foreach (var certificate in loaded)
            {
                certificate.Dispose();
            }
        }
    }

    private ApprovalKeyAttestationResult Judge(KeyDescription d)
    {
        if (d.Challenge.Length == 0 || d.AttestationSecurityLevel < _teeOrBetter || d.KeyMintSecurityLevel < _teeOrBetter)
        {
            return _refused;
        }

        var hw = d.Hardware;
        var shape = hw.Purposes.Contains(AuthorizationList.PurposeSign) && hw.Algorithm == AuthorizationList.AlgorithmEc
            && hw.KeySize == 256 && hw.Digests.Contains(AuthorizationList.DigestSha256) && hw.Origin == AuthorizationList.OriginGenerated;
        if (!shape)
        {
            return _refused;
        }

        if (_options.RequireVerifiedBoot && !(hw.DeviceLocked == true && hw.VerifiedBootState == AuthorizationList.BootVerified))
        {
            return _refused;
        }

        var perUse = !hw.NoAuthRequired && hw.UserAuthType is { } type && type != 0
            && (type & ~(AuthorizationList.AuthFingerprint | AuthorizationList.AuthFace)) == 0
            && hw.AuthTimeout is null or 0;
        return new ApprovalKeyAttestationResult(Verified: true, HardwareBacked: true, UserAuthPerUse: perUse);
    }

    private bool ChainOk(X509Certificate2 leaf, IEnumerable<X509Certificate2> intermediates)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = _time.GetUtcNow().UtcDateTime;
        foreach (var root in trustRoots)
        {
            chain.ChainPolicy.CustomTrustStore.Add(root);
        }

        foreach (var intermediate in intermediates)
        {
            chain.ChainPolicy.ExtraStore.Add(intermediate);
        }

        return chain.Build(leaf);
    }
}

/// <summary>Operator settings for the Android attestation check. Every default is the strict one.</summary>
public sealed class AndroidAttestationOptions
{
    /// <summary>Refuse a key whose root of trust is not a locked device with verified boot. Turn off only for a test device with an unlocked bootloader.</summary>
    public bool RequireVerifiedBoot { get; init; } = true;
}
