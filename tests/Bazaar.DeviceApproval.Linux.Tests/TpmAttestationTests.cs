using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.DeviceEnrolment.Tpm;

namespace Bazaar.DeviceApproval.Linux.Tests;

/// <summary>
/// Linux TPM attestation end to end (doc 32 section 5a.2): a real swtpm approval key, a real restricted AIK, the client's
/// <see cref="TpmAttestationSource"/>, and the server's <see cref="TpmApprovalKeyAttestor"/> on what comes out.
/// </summary>
public sealed class TpmAttestationTests(SwtpmFixture tpm) : IClassFixture<SwtpmFixture>, IDisposable
{
    private const string _aikHandle = "0x81010B2B";
    private readonly string _dir = Directory.CreateTempSubdirectory("bazaar-attest-").FullName;
    private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _rootKey.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private SystemTpmToolRunner Runner() => new(tpm.Options!);

    private async Task Run(string tool, params string[] args)
    {
        var r = await Runner().RunAsync(tool, args, TestContext.Current.CancellationToken);
        Assert.True(r.ExitCode == 0, $"{tool} failed: {r.StandardError}");
    }

    /// <summary>Makes a restricted AIK at the AIK handle (once per swtpm) and a root plus AIK certificate for it. Returns the root.</summary>
    private async Task<X509Certificate2> MakeAikAsync(bool ekuOk = true)
    {
        string P(string n) => Path.Combine(_dir, n);
        var existing = await Runner().RunAsync("tpm2_readpublic", ["-c", _aikHandle, "-f", "der", "-o", P("aik.der")], TestContext.Current.CancellationToken);
        if (existing.ExitCode != 0)
        {
            await Run("tpm2_createprimary", "-C", "o", "-g", "sha256", "-G", "ecc", "-c", P("p.ctx"));
            await Run("tpm2_create", "-C", P("p.ctx"), "-g", "sha256", "-G", "ecc256:ecdsa-sha256:null", "-a", "restricted|fixedtpm|fixedparent|sensitivedataorigin|userwithauth|sign", "-u", P("a.pub"), "-r", P("a.priv"));
            await Run("tpm2_flushcontext", "-t");
            await Run("tpm2_load", "-C", P("p.ctx"), "-u", P("a.pub"), "-r", P("a.priv"), "-c", P("a.ctx"));
            await Run("tpm2_evictcontrol", "-C", "o", "-c", P("a.ctx"), _aikHandle);
            await Run("tpm2_flushcontext", "-t");
            await Run("tpm2_readpublic", "-c", _aikHandle, "-f", "der", "-o", P("aik.der"));
        }

        var rootReq = new CertificateRequest("CN=Linux Enrol Root", _rootKey, HashAlgorithmName.SHA256);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var rootSelf = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var root = X509CertificateLoader.LoadCertificate(rootSelf.RawData);

        using var aikKey = ECDsa.Create();
        aikKey.ImportSubjectPublicKeyInfo(await File.ReadAllBytesAsync(P("aik.der"), TestContext.Current.CancellationToken), out _);
        var req = new CertificateRequest(new X500DistinguishedName("CN=Linux AIK"), new PublicKey(aikKey), HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        if (ekuOk)
        {
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("2.23.133.8.3")], true));
        }

        using var aikCert = req.Create(root.SubjectName, X509SignatureGenerator.CreateForECDsa(_rootKey), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10), RandomNumberGenerator.GetBytes(8));
        await File.WriteAllBytesAsync(P("aik.crt"), aikCert.RawData, TestContext.Current.CancellationToken);
        return root;
    }

    private async Task<(ProvisionedApprovalKey Key, X509Certificate2 Root)> ProvisionAsync(bool ekuOk = true)
    {
        var root = await MakeAikAsync(ekuOk);
        var source = new TpmAttestationSource(Runner(), tpm.Options!, new TpmAttestationOptions(_aikHandle, Path.Combine(_dir, "aik.crt")));
        var key = await new TpmApprovalKeyProvisioner(Runner(), tpm.Options, source).ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        return (key, root);
    }

    [Fact]
    public async Task A_swtpm_key_with_a_certified_aik_is_verified_for_linux_against_the_linux_roots()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var (key, root) = await ProvisionAsync();
        Assert.Equal(4, key.Attestation.Count);

        var attestor = new TpmApprovalKeyAttestor([], linuxTrustRoots: [root]);
        var ok = await attestor.VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken);

        Assert.True(ok.Verified);
        Assert.True(ok.HardwareBacked);
        // The same statement is refused for every other class, with the wrong roots, and for a different key.
        Assert.False((await attestor.VerifyAsync(DeviceClass.Windows, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken)).Verified);
        Assert.False((await attestor.VerifyAsync(DeviceClass.Other, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken)).Verified);
        Assert.False((await new TpmApprovalKeyAttestor([root]).VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken)).Verified);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False((await attestor.VerifyAsync(DeviceClass.Linux, other.ExportSubjectPublicKeyInfo(), key.Attestation, TestContext.Current.CancellationToken)).Verified);
        using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var stranger = new CertificateRequest("CN=Other Root", strangerKey, HashAlgorithmName.SHA256);
        stranger.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var strangerRoot = stranger.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(3));
        Assert.False((await new TpmApprovalKeyAttestor([], linuxTrustRoots: [strangerRoot]).VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken)).Verified);
        root.Dispose();
    }

    [Fact]
    public async Task A_tampered_certify_statement_or_signature_is_refused()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var (key, root) = await ProvisionAsync();
        var attestor = new TpmApprovalKeyAttestor([], linuxTrustRoots: [root]);

        var badInfo = key.Attestation.ToList();
        badInfo[0] = [.. badInfo[0]];
        badInfo[0][^3] ^= 0x01;
        var badSig = key.Attestation.ToList();
        badSig[2] = [.. badSig[2]];
        badSig[2][^2] ^= 0x01;

        Assert.False((await attestor.VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, badInfo, TestContext.Current.CancellationToken)).Verified);
        Assert.False((await attestor.VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, badSig, TestContext.Current.CancellationToken)).Verified);
        root.Dispose();
    }

    [Fact]
    public async Task An_aik_certificate_without_the_aik_eku_is_refused()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var (key, root) = await ProvisionAsync(ekuOk: false);

        var result = await new TpmApprovalKeyAttestor([], linuxTrustRoots: [root]).VerifyAsync(DeviceClass.Linux, key.PublicKeySpki, key.Attestation, TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        root.Dispose();
    }

    [Fact]
    public async Task Without_an_aik_setup_nothing_is_attested_and_a_missing_aik_key_yields_an_empty_list()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var key = await new TpmApprovalKeyProvisioner(Runner(), tpm.Options, new TpmAttestationSource(Runner(), tpm.Options!, null))
            .ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        Assert.Empty(key.Attestation);

        var missing = new TpmAttestationSource(Runner(), tpm.Options!, new TpmAttestationOptions("0x81010B99", Path.Combine(_dir, "none.crt")));
        Assert.Empty(await missing.AttestAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_aik_settings_are_read_only_when_complete_and_the_handle_is_valid()
    {
        var all = TpmAttestationOptions.FromEnvironment(n => n switch
        {
            "BAZAAR_APPROVAL_AIK_HANDLE" => "0x81010B2B",
            "BAZAAR_APPROVAL_AIK_CERT" => "/etc/bazaar/aik.crt",
            "BAZAAR_APPROVAL_AIK_CHAIN" => "/etc/bazaar/ca1.crt:/etc/bazaar/ca2.crt",
            _ => null,
        });
        Assert.NotNull(all);
        Assert.Equal(["/etc/bazaar/ca1.crt", "/etc/bazaar/ca2.crt"], all.IntermediatePaths);
        Assert.Null(TpmAttestationOptions.FromEnvironment(n => n == "BAZAAR_APPROVAL_AIK_HANDLE" ? "-c 0x1; id" : "/x"));
        Assert.Null(TpmAttestationOptions.FromEnvironment(n => n == "BAZAAR_APPROVAL_AIK_HANDLE" ? "0x81010B2B" : null));
    }
}
