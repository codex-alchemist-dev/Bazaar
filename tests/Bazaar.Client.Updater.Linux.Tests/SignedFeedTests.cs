using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Release.Sbom;
using Bazaar.UpdateFeed;

namespace Bazaar.Client.Updater.Linux.Tests;

/// <summary>The updater against a company feed signed the way Identity's update-feed signer and the SBOM module write it (doc 49 section 3.3, PROPOSED).</summary>
public sealed class SignedFeedTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private const string _version = "0.2.0";
    private static readonly System.Text.Json.JsonSerializerOptions _json = new(System.Text.Json.JsonSerializerDefaults.Web);

    private sealed class Key : IUpdateFeedSigner
    {
        private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(_ecdsa.ExportSubjectPublicKeyInfo()));

        public string Pem => _ecdsa.ExportSubjectPublicKeyInfoPem();

        public byte[] Envelope(ReadOnlySpan<byte> digest)
        {
            var sig = _ecdsa.SignData(digest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var envelope = new byte[6 + sig.Length];
            envelope[0] = 1;
            envelope[1] = 1;
            BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(2), 1);
            sig.CopyTo(envelope, 6);
            return envelope;
        }

        public Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default) =>
            Task.FromResult(new UpdateFeedSignature(Envelope(digest.Span), Fingerprint));
    }

    private sealed class Graph : IPackageGraphSource
    {
        public ValueTask<IReadOnlyList<SbomComponent>> ReadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<SbomComponent>>([new SbomComponent("Lib", "1.0.0", "pkg:nuget/Lib@1.0.0", null, "MIT")]);
    }

    private sealed record Signed(Rig Rig, byte[] Tarball, SignedSbom Sbom, string ArchiveName);

    private static async Task<Signed> PublishAsync(Key key, bool withSbom = true, string? attestedHash = null, byte[]? servedSbom = null, byte[]? signatureOverride = null, bool requireSbom = true)
    {
        var rig = new Rig();
        rig.Fs.CreateDirectory("/etc/bazaar", UnixFileMode.UserRead);
        await using (var file = rig.Fs.CreateFile(rig.Settings.PinnedKeyPath))
        {
            await file.WriteAsync(Encoding.ASCII.GetBytes(key.Pem), _ct);
        }

        rig.Settings = rig.Settings with { PinnedKeyFingerprint = key.Fingerprint, RequireSbom = requireSbom };
        var tarball = TarBuilder.Release(_version);
        var digest = SHA256.HashData(tarball);
        var manifest = rig.Publish(_version, tarball, fingerprint: key.Fingerprint, signature: Encoding.ASCII.GetBytes(Convert.ToBase64String(signatureOverride ?? key.Envelope(digest))));
        var name = manifest.Artifacts[0].Url[(manifest.Artifacts[0].Url.LastIndexOf('/') + 1)..];
        var attester = new ReleaseSbomAttester(new CycloneDxGenerator(new Graph(), new SbomValidator()), key, new SbomOptions());
        var sbom = await attester.AttestAsync(_version, [new SbomArchive(name, attestedHash ?? Convert.ToHexStringLower(digest))], _ct);
        if (withSbom)
        {
            rig.Source.Files["sbom/" + SbomAttestation.SbomFileName(_version)] = servedSbom ?? sbom.SbomJson;
            rig.Source.Files["sbom/" + SbomAttestation.AttestationFileName(_version)] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sbom.Attestation, _json);
        }

        return new Signed(rig, tarball, sbom, name);
    }

    [Fact]
    public async Task A_release_signed_by_the_pinned_key_with_a_matching_signed_sbom_installs_without_gpg()
    {
        var s = await PublishAsync(new Key());

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.Installed, result.Status);
        Assert.Empty(s.Rig.Gpg.Calls);
    }

    [Fact]
    public async Task A_release_with_no_sbom_is_refused_unless_the_build_does_not_require_one()
    {
        var refused = await (await PublishAsync(new Key(), withSbom: false)).Rig.Updater.ApplyAsync(_ct);
        var allowed = await (await PublishAsync(new Key(), withSbom: false, requireSbom: false)).Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.SbomRejected, refused.Status);
        Assert.Equal(UpdateStatus.Installed, allowed.Status);
    }

    [Fact]
    public async Task A_tampered_sbom_is_refused_even_when_the_build_does_not_require_one_and_nothing_is_installed()
    {
        var key = new Key();
        var s = await PublishAsync(key, requireSbom: false);
        var tampered = (byte[])s.Sbom.SbomJson.Clone();
        tampered[^3] ^= 1;
        s.Rig.Source.Files["sbom/" + SbomAttestation.SbomFileName(_version)] = tampered;

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.SbomRejected, result.Status);
        Assert.Null(s.Rig.Current);
    }

    [Fact]
    public async Task An_sbom_bound_to_a_different_package_is_refused()
    {
        var s = await PublishAsync(new Key(), attestedHash: new string('c', 64));

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.SbomRejected, result.Status);
        Assert.Contains("archive_hash_mismatch", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_sbom_signed_by_another_key_is_refused()
    {
        var key = new Key();
        var s = await PublishAsync(key);
        var other = new Key();
        var attester = new ReleaseSbomAttester(new CycloneDxGenerator(new Graph(), new SbomValidator()), other, new SbomOptions());
        var foreign = await attester.AttestAsync(_version, [new SbomArchive(s.ArchiveName, Rig.Hex(s.Tarball))], _ct);
        s.Rig.Source.Files["sbom/" + SbomAttestation.SbomFileName(_version)] = foreign.SbomJson;
        s.Rig.Source.Files["sbom/" + SbomAttestation.AttestationFileName(_version)] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(foreign.Attestation, _json);

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.SbomRejected, result.Status);
        Assert.Contains("wrong_key", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_package_signature_is_refused_before_the_sbom_is_read()
    {
        var key = new Key();
        var s = await PublishAsync(key, signatureOverride: new Key().Envelope(new byte[32]));

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.SignatureInvalid, result.Status);
        Assert.DoesNotContain(s.Rig.Source.Opened, u => u.StartsWith("sbom/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_file_that_is_not_the_pinned_key_is_refused()
    {
        var s = await PublishAsync(new Key());
        s.Rig.Settings = s.Rig.Settings with { PinnedKeyFingerprint = Rig.Hex([1]) };

        var result = await s.Rig.Updater.ApplyAsync(_ct);

        Assert.Equal(UpdateStatus.FingerprintMismatch, result.Status);
    }
}
