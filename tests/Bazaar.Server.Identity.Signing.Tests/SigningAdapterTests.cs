using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Signing;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Signing.Tests;

public sealed class SigningAdapterTests : IDisposable
{
    private sealed class FakeKek(string id, byte[] key) : IKekProvider
    {
        public string KekId { get; } = id;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            new AesGcmKeySealer(key).SealAsync(dek, associatedData, cancellationToken);

        public async ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            if (keyId != KekId)
            {
                throw new KekUnwrapException("unknown kek");
            }

            try
            {
                return await new AesGcmKeySealer(key).UnsealAsync(wrappedDek, associatedData, cancellationToken);
            }
            catch (CryptographicException)
            {
                throw new KekUnwrapException("bad wrap");
            }
        }
    }

    private sealed class Audit : ISigningAuditSink
    {
        public List<SigningAuditRecord> Records { get; } = [];

        public Task WriteAsync(SigningAuditRecord record, CancellationToken ct)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class Approve : ISigningApprovalGate
    {
        public Task<bool> ApproveAsync(SigningOperation operation, string purpose, int version, string actor, CancellationToken ct) => Task.FromResult(true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly Audit _audit = new();
    private readonly InMemorySigningKeyStore _store = new();
    private readonly byte[] _kekBytes = RandomNumberGenerator.GetBytes(32);
    private readonly SigningKeyService _keys;

    public SigningAdapterTests() =>
        _keys = new SigningKeyService([new EcdsaP256Engine()], new KekKeySealer(new FakeKek("kek-1", _kekBytes)), _store, _audit, new Approve());

    public void Dispose() => _keys.Dispose();

    [Fact]
    public async Task The_real_update_feed_signature_verifies_with_the_client_checker_and_the_pinned_public_key()
    {
        var digest = SHA256.HashData("a package"u8.ToArray());
        var signed = await new UpdateFeedSigner(_keys).SignAsync(digest, Ct);
        var info = await _keys.GetPublicKeyAsync(UpdateFeedSigner.Purpose, "test", Ct);
        var checker = new Bazaar.Release.Sbom.EcdsaP256EnvelopeChecker(info.PublicKey);

        Assert.Equal(info.Fingerprint, checker.KeyFingerprint);
        Assert.Equal(signed.KeyFingerprint, checker.KeyFingerprint);
        Assert.True(checker.Verify(digest, signed.Envelope));
        Assert.False(checker.Verify(SHA256.HashData("another"u8.ToArray()), signed.Envelope));
        // The Windows verifier in Bazaar.Updates takes the package itself and must agree with the same envelope.
        Assert.True(new Bazaar.Updates.EcdsaEnvelopeSignatureVerifier(info.PublicKey).Verify("a package"u8, signed.Envelope));
    }

    [Fact]
    public async Task Status_signature_names_the_algorithm_and_key_and_verifies_with_the_published_key()
    {
        var signer = new StatusSnapshotSigner(_keys);
        var json = Encoding.UTF8.GetBytes("{\"status\":\"ok\"}");
        var sig = await signer.SignAsync(json, Ct);
        Assert.Equal("ecdsa-p256-sha256", sig.Algorithm);
        Assert.Equal("status-1", sig.KeyId);

        using var doc = JsonDocument.Parse((await signer.PublicKeyDocumentAsync(Ct)).ToArray());
        var key = doc.RootElement.GetProperty("keys")[0];
        Assert.Equal("status-1", key.GetProperty("id").GetString());
        var pub = Convert.FromBase64String(key.GetProperty("public").GetString()!);
        Assert.True(new EcdsaP256Engine().Verify(pub, json, sig.Signature));
    }

    [Fact]
    public async Task Status_signer_after_rotation_signs_with_the_new_key_and_lists_both()
    {
        var signer = new StatusSnapshotSigner(_keys);
        await signer.SignAsync(new byte[] { 1 }, Ct);
        await _keys.RotateAsync("status", "owner", Ct);
        Assert.Equal("status-2", (await signer.SignAsync(new byte[] { 1 }, Ct)).KeyId);
        using var doc = JsonDocument.Parse((await signer.PublicKeyDocumentAsync(Ct)).ToArray());
        Assert.Equal(2, doc.RootElement.GetProperty("keys").GetArrayLength());
    }

    [Fact]
    public async Task Status_signer_refuses_when_the_key_service_refuses()
    {
        var failing = new SigningKeyService([], new KekKeySealer(new FakeKek("kek-1", _kekBytes)), _store, _audit);
        await Assert.ThrowsAsync<SigningUnavailableException>(async () => await new StatusSnapshotSigner(failing).SignAsync(new byte[] { 1 }, Ct));
        Assert.Empty(await _store.ListAsync("status", Ct));
    }

    [Fact]
    public async Task Export_envelope_round_trips_and_carries_algorithm_and_version()
    {
        var signer = new ExportSnapshotSigner(_keys);
        var payload = Encoding.UTF8.GetBytes("token payload");
        var r = await signer.SignAsync(payload, Ct);
        Assert.True(r.Ok);
        Assert.Equal(1, r.Signature![0]);
        Assert.Equal((byte)SigningAlgorithm.EcdsaP256Sha256, r.Signature[1]);
        Assert.Equal(1, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(r.Signature.AsSpan(2)));
        Assert.True(await signer.VerifyAsync(payload, r.Signature, Ct));
        Assert.False(await signer.VerifyAsync(Encoding.UTF8.GetBytes("other"), r.Signature, Ct));
    }

    [Fact]
    public async Task Export_old_tokens_still_verify_after_rotation()
    {
        var signer = new ExportSnapshotSigner(_keys);
        var payload = new byte[] { 9, 9 };
        var old = (await signer.SignAsync(payload, Ct)).Signature!;
        await _keys.RotateAsync("export", "owner", Ct);
        Assert.True(await signer.VerifyAsync(payload, old, Ct));
        var fresh = (await signer.SignAsync(payload, Ct)).Signature!;
        Assert.Equal(2, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(fresh.AsSpan(2)));
    }

    [Fact]
    public async Task Export_verify_rejects_tampered_or_malformed_envelopes()
    {
        var signer = new ExportSnapshotSigner(_keys);
        var payload = new byte[] { 1, 2, 3 };
        var good = (await signer.SignAsync(payload, Ct)).Signature!;
        var wrongAlg = (byte[])good.Clone();
        wrongAlg[1] = (byte)SigningAlgorithm.Ed25519;
        var wrongVersion = (byte[])good.Clone();
        wrongVersion[5] = 7;
        var badFormat = (byte[])good.Clone();
        badFormat[0] = 2;
        Assert.False(await signer.VerifyAsync(payload, wrongAlg, Ct));
        Assert.False(await signer.VerifyAsync(payload, wrongVersion, Ct));
        Assert.False(await signer.VerifyAsync(payload, badFormat, Ct));
        Assert.False(await signer.VerifyAsync(payload, new byte[3], Ct));
        Assert.False(await signer.VerifyAsync(payload, good.AsMemory(0, 40).ToArray(), Ct));
    }

    [Fact]
    public async Task Export_signer_fails_closed_when_the_key_service_refuses()
    {
        var failing = new SigningKeyService([], new KekKeySealer(new FakeKek("kek-1", _kekBytes)), _store, _audit);
        var r = await new ExportSnapshotSigner(failing).SignAsync(new byte[] { 1 }, Ct);
        Assert.False(r.Ok);
        Assert.Equal(ExportSnapshotSigner.KeyRefused, r.ErrorCode);
    }

    [Fact]
    public async Task Bundle_manifest_signer_signs_in_the_raw_form_the_bundle_verifier_reads_and_tampering_fails()
    {
        var signer = new ExportBundleManifestSigner(_keys);
        var manifest = Encoding.UTF8.GetBytes("{\"files\":[]}");
        Assert.True(await signer.IsAvailableAsync(Ct));

        var r = await signer.SignManifestAsync(manifest, Ct);

        Assert.True(r.Ok);
        Assert.Equal(64, r.Signature!.Length);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(r.PublicKey, out _);
        Assert.True(ecdsa.VerifyData(manifest, r.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        manifest[2] ^= 1;
        Assert.False(ecdsa.VerifyData(manifest, r.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task Bundle_manifest_signer_fails_closed_when_the_key_service_refuses()
    {
        var failing = new SigningKeyService([], new KekKeySealer(new FakeKek("kek-1", _kekBytes)), _store, _audit);
        var signer = new ExportBundleManifestSigner(failing);

        Assert.False(await signer.IsAvailableAsync(Ct));
        var r = await signer.SignManifestAsync(new byte[] { 1 }, Ct);
        Assert.False(r.Ok);
        Assert.Equal(ExportBundleManifestSigner.KeyRefused, r.ErrorCode);
    }

    [Fact]
    public async Task The_null_manifest_signer_is_fail_closed()
    {
        Assert.False(await NullBundleManifestSigner.Instance.IsAvailableAsync(Ct));
        Assert.False((await NullBundleManifestSigner.Instance.SignManifestAsync(new byte[] { 1 }, Ct)).Ok);
    }

    [Fact]
    public async Task Kek_sealer_opens_old_keys_after_the_kek_id_changes_and_refuses_an_unknown_id()
    {
        var sealer = new KekKeySealer(new FakeKek("kek-1", _kekBytes));
        var aad = new byte[] { 5 };
        var sealedValue = await sealer.SealAsync(new byte[] { 1, 2, 3 }, aad, Ct);
        Assert.Equal([1, 2, 3], await sealer.UnsealAsync(sealedValue, aad, Ct));
        await Assert.ThrowsAsync<CryptographicException>(async () => await sealer.UnsealAsync(sealedValue, new byte[] { 6 }, Ct));
        await Assert.ThrowsAsync<CryptographicException>(async () => await new KekKeySealer(new FakeKek("kek-2", _kekBytes)).UnsealAsync(sealedValue, aad, Ct));
        await Assert.ThrowsAsync<CryptographicException>(async () => await sealer.UnsealAsync(new byte[2], aad, Ct));
    }

    [Fact]
    public async Task Signing_is_audited_by_digest_and_never_by_key_bytes()
    {
        await new StatusSnapshotSigner(_keys).SignAsync(new byte[] { 1 }, Ct);
        Assert.Contains(_audit.Records, r => r.Operation == SigningOperation.Create && r.Actor == "status-snapshot-signer");
        Assert.Contains(_audit.Records, r => r.Operation == SigningOperation.Sign && r.MessageDigest.Length == 64);
    }

    [Fact]
    public async Task Component_binds_signers_when_a_key_service_exists_and_refuses_when_not()
    {
        var component = new IdentitySigningComponent();
        var none = new ServiceCollection();
        component.AddServices(none, new ConfigurationBuilder().Build());
        using var p0 = none.BuildServiceProvider();
        Assert.False((await p0.GetRequiredService<Bazaar.Server.ExportFramework.ISnapshotSigner>().SignAsync(new byte[] { 1 }, Ct)).Ok);
        await Assert.ThrowsAsync<SigningUnavailableException>(async () =>
            await p0.GetRequiredService<Bazaar.Server.StatusIncidents.Abstractions.ISnapshotSigner>().SignAsync(new byte[] { 1 }, Ct));

        var with = new ServiceCollection();
        with.AddSingleton<ISigningKeyService>(_keys);
        component.AddServices(with, new ConfigurationBuilder().Build());
        using var p1 = with.BuildServiceProvider();
        Assert.True((await p1.GetRequiredService<Bazaar.Server.ExportFramework.ISnapshotSigner>().SignAsync(new byte[] { 1 }, Ct)).Ok);
        Assert.IsType<StatusSnapshotSigner>(p1.GetRequiredService<Bazaar.Server.StatusIncidents.Abstractions.ISnapshotSigner>());
    }
}

public sealed class SigningCompositionTests
{
    private sealed class Log : Bazaar.Server.Security.Audit.IAuditLog
    {
        public List<Bazaar.Server.Security.Audit.AuditEntry> Entries { get; } = [];

        public Task AppendAsync(Bazaar.Server.Security.Audit.AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Kek : IKekProvider
    {
        private readonly AesGcmKeySealer _inner = new(RandomNumberGenerator.GetBytes(32));
        public string KekId => "k";
        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) => _inner.SealAsync(dek, associatedData, cancellationToken);
        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) => _inner.UnsealAsync(wrappedDek, associatedData, cancellationToken);
    }

    [Fact]
    public async Task With_kek_store_and_audit_log_the_component_builds_the_key_service_and_signs_with_an_audit_trail()
    {
        var log = new Log();
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(new Kek());
        services.AddSingleton<Cdax.Identity.Signing.ISigningKeyStore>(new InMemorySigningKeyStore());
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(log);
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        var r = await sp.GetRequiredService<Bazaar.Server.ExportFramework.ISnapshotSigner>().SignAsync(new byte[] { 1 }, TestContext.Current.CancellationToken);
        Assert.True(r.Ok);
        Assert.Contains(log.Entries, e => e.Kind == "identity.signing.create" && e.Payload.Contains("\"purpose\":\"export\"", StringComparison.Ordinal));
        Assert.Contains(log.Entries, e => e.Kind == "identity.signing.sign" && e.Payload.Contains("\"digest\":\"", StringComparison.Ordinal));
        Assert.All(log.Entries, e => Assert.Equal("export-snapshot-signer", e.Actor));
    }

    [Fact]
    public async Task A_key_store_that_cannot_be_built_leaves_the_signers_refusing_and_does_not_throw()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(new Kek());
        services.AddSingleton<Cdax.Identity.Signing.ISigningKeyStore>(_ => throw new InvalidOperationException("No database is composed."));
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new Log());
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        var exportSigner = sp.GetRequiredService<Bazaar.Server.ExportFramework.ISnapshotSigner>();
        Assert.False((await exportSigner.SignAsync(new byte[] { 1 }, TestContext.Current.CancellationToken)).Ok);
        await Assert.ThrowsAsync<SigningUnavailableException>(async () =>
            await sp.GetRequiredService<Bazaar.Server.StatusIncidents.Abstractions.ISnapshotSigner>().SignAsync(new byte[] { 1 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_an_approval_gate_rotation_is_refused()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(new Kek());
        services.AddSingleton<Cdax.Identity.Signing.ISigningKeyStore>(new InMemorySigningKeyStore());
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new Log());
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<Bazaar.Server.ExportFramework.ISnapshotSigner>().SignAsync(new byte[] { 1 }, TestContext.Current.CancellationToken);
        var keys = Assert.IsAssignableFrom<ISigningKeyService>(typeof(IdentitySigningComponent).Assembly
            .GetType("Bazaar.Server.Identity.Signing.SigningServiceHolder")!.GetProperty("Service")!
            .GetValue(sp.GetRequiredService(typeof(IdentitySigningComponent).Assembly.GetType("Bazaar.Server.Identity.Signing.SigningServiceHolder")!)));
        var ex = await Assert.ThrowsAsync<SigningKeyException>(() => keys.RotateAsync("export", "owner", TestContext.Current.CancellationToken));
        Assert.Equal(SigningFailure.ApprovalDenied, ex.Reason);
    }

    [Fact]
    public void The_built_key_service_is_resolvable_as_ISigningKeyService_for_other_modules()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(new Kek());
        services.AddSingleton<Cdax.Identity.Signing.ISigningKeyStore>(new InMemorySigningKeyStore());
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new Log());
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetService<ISigningKeyService>());
    }

    [Fact]
    public void A_host_supplied_key_service_is_used_and_not_wrapped()
    {
        var services = new ServiceCollection();
        var hostKeys = new HostKeys();
        services.AddSingleton<ISigningKeyService>(hostKeys);
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Same(hostKeys, sp.GetService<ISigningKeyService>());
    }

    [Fact]
    public void Without_kek_store_or_audit_log_no_key_service_resolves()
    {
        var services = new ServiceCollection();
        new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Null(sp.GetService<ISigningKeyService>());
    }

    private sealed class HostKeys : ISigningKeyService
    {
        public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct) => throw new NotSupportedException();
        public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();
        public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) => throw new NotSupportedException();
        public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();
    }
}
