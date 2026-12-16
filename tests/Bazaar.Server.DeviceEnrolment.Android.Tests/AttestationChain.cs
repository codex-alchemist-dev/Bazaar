using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bazaar.Server.DeviceEnrolment.Android.Tests;

/// <summary>Test only. Builds an Android-shaped attestation chain (root, intermediate, leaf with the key description extension) around a software key, so the verifier is judged on real signatures and real ASN.1.</summary>
public sealed class AttestationChain : IDisposable
{
    public required X509Certificate2 Root { get; init; }
    public required byte[] Leaf { get; init; }
    public required byte[] Intermediate { get; init; }
    public required byte[] ApprovalSpki { get; init; }
    public IReadOnlyList<byte[]> Chain => [Leaf, Intermediate];

    public void Dispose() => Root.Dispose();

    public sealed record Shape(
        int AttestationLevel = 1,
        int KeyMintLevel = 1,
        byte[]? Challenge = null,
        int Origin = 0,
        int Algorithm = 3,
        int KeySize = 256,
        bool Sign = true,
        bool Sha256 = true,
        bool NoAuthRequired = false,
        int? AuthType = 2,
        int? Timeout = 0,
        bool Locked = true,
        int BootState = 0);

    public static AttestationChain Build(Shape? shape = null, bool leafIsCa = false, ECDsa? attestedKey = null, DateTimeOffset? notAfter = null)
    {
        using var authority = new Authority(notAfter);
        return authority.Issue(shape, leafIsCa, attestedKey);
    }

    /// <summary>A root and an intermediate that can issue many attested leaves, so a host can trust the root once and a test can enrol many keys.</summary>
    public sealed class Authority : IDisposable
    {
        private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly X509Certificate2 _root;
        private readonly X509Certificate2 _intermediate;
        private readonly DateTimeOffset _end;

        public Authority(DateTimeOffset? notAfter = null)
        {
            _end = notAfter ?? DateTimeOffset.UtcNow.AddDays(30);
            var rootRequest = new CertificateRequest("CN=Test Attestation Root", _rootKey, HashAlgorithmName.SHA256);
            rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            _root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), _end);
            var intermediateRequest = new CertificateRequest("CN=Test Attestation Intermediate", _intermediateKey, HashAlgorithmName.SHA256);
            intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var unkeyed = intermediateRequest.Create(_root, DateTimeOffset.UtcNow.AddDays(-1), _end, RandomNumberGenerator.GetBytes(8));
            _intermediate = unkeyed.CopyWithPrivateKey(_intermediateKey);
        }

        /// <summary>The root certificate without its private key: what an operator puts in the trust directory.</summary>
        public byte[] RootDer => _root.RawData;

        public AttestationChain Issue(Shape? shape = null, bool leafIsCa = false, ECDsa? attestedKey = null)
        {
            shape ??= new Shape();
            var key = attestedKey ?? ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var leafRequest = new CertificateRequest("CN=Android Keystore Key", key, HashAlgorithmName.SHA256);
            leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(leafIsCa, false, 0, true));
            leafRequest.CertificateExtensions.Add(new X509Extension(new Oid(AndroidKeyAttestationVerifier.KeyDescriptionOid), KeyDescription(shape), critical: false));
            using var leaf = leafRequest.Create(_intermediate, DateTimeOffset.UtcNow.AddDays(-1), _end, RandomNumberGenerator.GetBytes(8));
            return new AttestationChain
            {
                Root = X509CertificateLoader.LoadCertificate(_root.RawData),
                Leaf = leaf.RawData,
                Intermediate = _intermediate.RawData,
                ApprovalSpki = key.ExportSubjectPublicKeyInfo(),
            };
        }

        public void Dispose()
        {
            _root.Dispose();
            _intermediate.Dispose();
            _rootKey.Dispose();
            _intermediateKey.Dispose();
        }
    }

    private static byte[] KeyDescription(Shape s)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            w.WriteInteger(300);
            w.WriteEnumeratedValue((SecurityLevel)s.AttestationLevel);
            w.WriteInteger(300);
            w.WriteEnumeratedValue((SecurityLevel)s.KeyMintLevel);
            w.WriteOctetString(s.Challenge ?? RandomNumberGenerator.GetBytes(32));
            w.WriteOctetString([]);
            using (w.PushSequence())
            {
                // softwareEnforced: creation time only, as a real device writes it.
                using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 701, isConstructed: true)))
                {
                    w.WriteInteger(1_700_000_000_000);
                }
            }

            using (w.PushSequence())
            {
                if (s.Sign)
                {
                    using (w.PushSequence(Tag(1)))
                    using (w.PushSetOf())
                    {
                        w.WriteInteger(2);
                    }
                }

                using (w.PushSequence(Tag(2)))
                {
                    w.WriteInteger(s.Algorithm);
                }

                using (w.PushSequence(Tag(3)))
                {
                    w.WriteInteger(s.KeySize);
                }

                if (s.Sha256)
                {
                    using (w.PushSequence(Tag(5)))
                    using (w.PushSetOf())
                    {
                        w.WriteInteger(4);
                    }
                }

                if (s.NoAuthRequired)
                {
                    using (w.PushSequence(Tag(503)))
                    {
                        w.WriteNull();
                    }
                }

                if (s.AuthType is { } type)
                {
                    using (w.PushSequence(Tag(504)))
                    {
                        w.WriteInteger(type);
                    }
                }

                if (s.Timeout is { } timeout)
                {
                    using (w.PushSequence(Tag(505)))
                    {
                        w.WriteInteger(timeout);
                    }
                }

                using (w.PushSequence(Tag(702)))
                {
                    w.WriteInteger(s.Origin);
                }

                using (w.PushSequence(Tag(704)))
                using (w.PushSequence())
                {
                    w.WriteOctetString(RandomNumberGenerator.GetBytes(32));
                    w.WriteBoolean(s.Locked);
                    w.WriteEnumeratedValue((BootState)s.BootState);
                    w.WriteOctetString(RandomNumberGenerator.GetBytes(32));
                }
            }
        }

        return w.Encode();
    }

    private static Asn1Tag Tag(int number) => new(TagClass.ContextSpecific, number, isConstructed: true);

    private enum SecurityLevel
    {
        Software = 0,
        TrustedEnvironment = 1,
        StrongBox = 2,
    }

    private enum BootState
    {
        Verified = 0,
        SelfSigned = 1,
        Unverified = 2,
        Failed = 3,
    }
}
