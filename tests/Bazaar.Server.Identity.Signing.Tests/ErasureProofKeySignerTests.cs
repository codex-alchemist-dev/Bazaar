using System.Security.Cryptography;
using Bazaar.Erasure;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Signing;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Signing.Tests;

public sealed class ErasureProofKeySignerTests : IDisposable
{
    private sealed class FakeKek(byte[] key) : IKekProvider
    {
        public string KekId => "kek-1";

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            new AesGcmKeySealer(key).SealAsync(dek, associatedData, cancellationToken);

        public async ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            await new AesGcmKeySealer(key).UnsealAsync(wrappedDek, associatedData, cancellationToken);
    }

    private sealed class Audit : ISigningAuditSink
    {
        public Task WriteAsync(SigningAuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Approve : ISigningApprovalGate
    {
        public Task<bool> ApproveAsync(SigningOperation operation, string purpose, int version, string actor, CancellationToken ct) => Task.FromResult(true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SigningKeyService _keys = new(
        [new EcdsaP256Engine()], new KekKeySealer(new FakeKek(RandomNumberGenerator.GetBytes(32))), new InMemorySigningKeyStore(), new Audit(), new Approve());
    private static readonly byte[] _data = "proof bytes"u8.ToArray();

    public void Dispose() => _keys.Dispose();

    [Fact]
    public async Task The_first_lookup_creates_the_key_and_names_version_1()
    {
        var signer = new ErasureProofKeySigner(_keys);

        Assert.Equal("erasure-proof/v1", await signer.GetLiveKeyIdAsync(Ct));
        Assert.Equal("erasure-proof/v1", await signer.GetLiveKeyIdAsync(Ct));
    }

    [Fact]
    public async Task Pinned_signing_succeeds_and_verifies_against_the_named_version_with_the_service_key()
    {
        var signer = new ErasureProofKeySigner(_keys);
        var id = await signer.GetLiveKeyIdAsync(Ct);

        var signature = await signer.SignAsync(id, _data, Ct);

        Assert.True(await signer.VerifyAsync(id, _data, signature, Ct));
        var info = await _keys.GetPublicKeyAsync(ErasureProofKeySigner.Purpose, "test", Ct);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(info.PublicKey, out _);
        Assert.True(ecdsa.VerifyData(_data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task A_rotation_between_the_lookup_and_the_signing_fails_closed_and_returns_no_signature()
    {
        var signer = new ErasureProofKeySigner(_keys);
        var id = await signer.GetLiveKeyIdAsync(Ct);
        await _keys.RotateAsync(ErasureProofKeySigner.Purpose, "owner", Ct);

        var ex = await Assert.ThrowsAsync<ErasureProofKeyNotLiveException>(async () => await signer.SignAsync(id, _data, Ct));

        Assert.Equal(id, ex.KeyId);
        Assert.Equal("erasure-proof/v2", await signer.GetLiveKeyIdAsync(Ct));
    }

    [Fact]
    public async Task An_old_signature_still_verifies_after_rotation_only_against_its_own_version()
    {
        var signer = new ErasureProofKeySigner(_keys);
        var v1 = await signer.GetLiveKeyIdAsync(Ct);
        var signature = await signer.SignAsync(v1, _data, Ct);
        await _keys.RotateAsync(ErasureProofKeySigner.Purpose, "owner", Ct);

        Assert.True(await signer.VerifyAsync(v1, _data, signature, Ct));
        Assert.False(await signer.VerifyAsync("erasure-proof/v2", _data, signature, Ct));
    }

    [Fact]
    public async Task A_tampered_message_or_signature_does_not_verify()
    {
        var signer = new ErasureProofKeySigner(_keys);
        var id = await signer.GetLiveKeyIdAsync(Ct);
        var signature = await signer.SignAsync(id, _data, Ct);
        var flipped = (byte[])signature.Clone();
        flipped[0] ^= 1;

        Assert.False(await signer.VerifyAsync(id, "other bytes"u8.ToArray(), signature, Ct));
        Assert.False(await signer.VerifyAsync(id, _data, flipped, Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("erasure-proof")]
    [InlineData("erasure-proof/v0")]
    [InlineData("erasure-proof/v-1")]
    [InlineData("erasure-proof/v01")]
    [InlineData("erasure-proof/vx")]
    [InlineData("export/v1")]
    [InlineData("erasure-proof/v99")]
    public async Task A_malformed_or_unknown_key_id_never_verifies_and_never_signs(string id)
    {
        var signer = new ErasureProofKeySigner(_keys);
        await signer.GetLiveKeyIdAsync(Ct);

        Assert.False(await signer.VerifyAsync(id, _data, new byte[64], Ct));
        await Assert.ThrowsAnyAsync<ErasureProofSigningException>(async () => await signer.SignAsync(id, _data, Ct));
    }

    [Fact]
    public async Task The_unavailable_signer_reports_unavailable_and_never_verifies()
    {
        var signer = UnavailableSignerProbe.Create();

        await Assert.ThrowsAsync<ErasureProofSignerUnavailableException>(async () => await signer.GetLiveKeyIdAsync(Ct));
        await Assert.ThrowsAsync<ErasureProofSignerUnavailableException>(async () => await signer.SignAsync("erasure-proof/v1", _data, Ct));
        Assert.False(await signer.VerifyAsync("erasure-proof/v1", _data, new byte[64], Ct));
    }

    [Fact]
    public async Task The_component_registers_the_unavailable_signer_when_no_key_service_exists_and_the_real_one_otherwise()
    {
        var withKeys = new ServiceCollection();
        withKeys.AddSingleton<ISigningKeyService>(_keys);
        new IdentitySigningComponent().AddServices(withKeys, new ConfigurationBuilder().Build());
        using var provider = withKeys.BuildServiceProvider();

        var signer = provider.GetRequiredService<IErasureProofSigner>();

        Assert.IsType<ErasureProofKeySigner>(signer);
        Assert.Equal("erasure-proof/v1", await signer.GetLiveKeyIdAsync(Ct));

        var none = new ServiceCollection();
        new IdentitySigningComponent().AddServices(none, new ConfigurationBuilder().Build());
        using var emptyProvider = none.BuildServiceProvider();
        await Assert.ThrowsAsync<ErasureProofSignerUnavailableException>(async () =>
            await emptyProvider.GetRequiredService<IErasureProofSigner>().GetLiveKeyIdAsync(Ct));
    }

    // The unavailable signer is internal; the component hands it out when no key service exists, so the test reaches it through DI above.
    private sealed class UnavailableSignerProbe
    {
        public static IErasureProofSigner Create()
        {
            var services = new ServiceCollection();
            new IdentitySigningComponent().AddServices(services, new ConfigurationBuilder().Build());
            return services.BuildServiceProvider().GetRequiredService<IErasureProofSigner>();
        }
    }
}
