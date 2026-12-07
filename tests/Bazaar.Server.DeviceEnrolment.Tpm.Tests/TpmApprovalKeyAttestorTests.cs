using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bazaar.Server.DeviceEnrolment.Tpm.Tests;

public sealed class TpmApprovalKeyAttestorTests : IDisposable
{
    private const uint _goodAttrs = TpmPublicArea.FixedTpm | TpmPublicArea.FixedParent | TpmPublicArea.SensitiveDataOrigin | TpmPublicArea.Sign;
    private readonly ECDsa _approval = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly RSA _aikKey = RSA.Create(2048);
    private readonly X509Certificate2 _root;
    private readonly X509Certificate2 _aik;

    public TpmApprovalKeyAttestorTests()
    {
        var rootReq = new CertificateRequest("CN=Test TPM Root", _rootKey, HashAlgorithmName.SHA256);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        _root = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _aik = MakeAik(true);
    }

    public void Dispose()
    {
        _approval.Dispose();
        _rootKey.Dispose();
        _aikKey.Dispose();
        _root.Dispose();
        _aik.Dispose();
    }

    private X509Certificate2 MakeAik(bool withEku)
    {
        var req = new CertificateRequest("CN=AIK", _aikKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        if (withEku)
        {
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("2.23.133.8.3")], true));
        }

        var serial = RandomNumberGenerator.GetBytes(8);
        using var cert = req.Create(_root.SubjectName, X509SignatureGenerator.CreateForECDsa(_rootKey), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10), serial);
        return X509CertificateLoader.LoadCertificate(cert.RawData);
    }

    private static byte[] Sized(byte[] b) => [(byte)(b.Length >> 8), (byte)b.Length, .. b];

    private static byte[] U16(ushort v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); return b; }

    private static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }

    private byte[] PubArea(uint attrs = _goodAttrs, ECDsa? key = null)
    {
        var p = (key ?? _approval).ExportParameters(false);
        return [.. U16(TpmPublicArea.AlgEcc), .. U16(TpmPublicArea.AlgSha256), .. U32(attrs), .. Sized([]), .. U16(0x0010), .. U16(0x0010),
            .. U16(TpmPublicArea.CurveP256), .. U16(0x0010), .. Sized(p.Q.X!), .. Sized(p.Q.Y!)];
    }

    private static byte[] CertInfo(byte[] extra, byte[] pubArea) =>
        [.. U32(TpmCertifyInfo.Magic), .. U16(TpmCertifyInfo.TypeCertify), .. Sized([]), .. Sized(extra), .. new byte[17], .. new byte[8],
         .. Sized([.. U16(TpmPublicArea.AlgSha256), .. SHA256.HashData(pubArea)]), .. Sized([])];

    private List<byte[]> Good(out byte[] spki, Action<List<byte[]>>? tamper = null)
    {
        spki = _approval.ExportSubjectPublicKeyInfo();
        var pub = PubArea();
        var info = CertInfo(SHA256.HashData(spki), pub);
        var list = new List<byte[]> { info, pub, _aikKey.SignData(info, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), _aik.RawData };
        tamper?.Invoke(list);
        return list;
    }

    private TpmApprovalKeyAttestor Attestor() => new([_root]);

    private static async Task<bool> VerifiedAsync(TpmApprovalKeyAttestor a, DeviceClass c, byte[] spki, List<byte[]> att) =>
        (await a.VerifyAsync(c, spki, att, TestContext.Current.CancellationToken)).Verified;

    [Fact]
    public async Task A_correct_windows_statement_verifies_as_hardware_backed()
    {
        var att = Good(out var spki);

        var r = await Attestor().VerifyAsync(DeviceClass.Windows, spki, att, TestContext.Current.CancellationToken);

        Assert.True(r.Verified);
        Assert.True(r.HardwareBacked);
        Assert.False(r.UserAuthPerUse);
    }

    [Fact]
    public async Task No_trust_roots_or_another_device_class_is_refused()
    {
        var att = Good(out var spki);

        Assert.False(await VerifiedAsync(new TpmApprovalKeyAttestor([]), DeviceClass.Windows, spki, att));
        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Android, spki, att));
        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Linux, spki, att));
    }

    [Fact]
    public async Task A_different_approval_key_is_refused()
    {
        var att = Good(out _);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Windows, other.ExportSubjectPublicKeyInfo(), att));
    }

    [Fact]
    public async Task Tampered_cert_info_signature_or_name_is_refused()
    {
        var a = Attestor();
        var att = Good(out var spki, l => l[0] = [.. l[0][..^1], (byte)(l[0][^1] ^ 1)]);
        Assert.False(await VerifiedAsync(a, DeviceClass.Windows, spki, att));

        att = Good(out spki, l => l[2] = [.. l[2][..^1], (byte)(l[2][^1] ^ 1)]);
        Assert.False(await VerifiedAsync(a, DeviceClass.Windows, spki, att));

        att = Good(out spki, l => l[1] = PubArea(_goodAttrs, ECDsa.Create(ECCurve.NamedCurves.nistP256)));
        Assert.False(await VerifiedAsync(a, DeviceClass.Windows, spki, att));
    }

    [Fact]
    public async Task A_key_that_is_not_fixed_to_the_tpm_is_refused()
    {
        var att = Good(out var spki, l =>
        {
            var pub = PubArea(_goodAttrs & ~TpmPublicArea.FixedTpm);
            var info = CertInfo(SHA256.HashData(_approval.ExportSubjectPublicKeyInfo()), pub);
            l[0] = info;
            l[1] = pub;
            l[2] = _aikKey.SignData(info, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        });

        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Windows, spki, att));
    }

    [Fact]
    public async Task An_aik_without_the_aik_eku_or_from_an_untrusted_root_is_refused()
    {
        using var noEku = MakeAik(false);
        var att = Good(out var spki, l => l[3] = noEku.RawData);
        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Windows, spki, att));

        using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Other Root", strangerKey, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var stranger = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        Assert.False(await VerifiedAsync(new TpmApprovalKeyAttestor([stranger]), DeviceClass.Windows, spki, Good(out _)));
    }

    [Fact]
    public async Task Garbage_never_throws_and_is_refused()
    {
        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Windows, [1, 2], [[1], [2], [3], [4]]));
        Assert.False(await VerifiedAsync(Attestor(), DeviceClass.Windows, _approval.ExportSubjectPublicKeyInfo(), []));
    }
}
