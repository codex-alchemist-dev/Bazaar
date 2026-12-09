using System.Security.Cryptography;
using Bazaar.Erasure;

namespace Bazaar.Server.Security.Tests.Erasure;

public class ErasureProofVerifierTests
{
    private static readonly DateTimeOffset _erasedAt = new(2026, 11, 13, 9, 30, 0, TimeSpan.Zero);

    private static readonly byte[] _fixedSignature = [1, 2, 3, 4];

    private static ErasureProof Proof(string signingKeyId) => ErasureProof.Create(
        SHA256.HashData([1]),
        ["key-a"],
        ["gc-messages"],
        _erasedAt.AddDays(30),
        _erasedAt,
        signingKeyId);

    /// <summary>Fake signer that accepts only the fixed signature, and only for the key id it was made with.</summary>
    private sealed class EchoSigner(string keyId) : IErasureProofSigner
    {
        public string? LastVerifiedKeyId { get; private set; }

        public byte[]? LastVerified { get; private set; }

        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => ValueTask.FromResult(keyId);

        public ValueTask<byte[]> SignAsync(string signingKeyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            ValueTask.FromResult(_fixedSignature.ToArray());

        public ValueTask<bool> VerifyAsync(string signingKeyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default)
        {
            LastVerifiedKeyId = signingKeyId;
            LastVerified = data.ToArray();
            return ValueTask.FromResult(signingKeyId == keyId && signature.Span.SequenceEqual(_fixedSignature));
        }
    }

    [Fact]
    public async Task Verify_accepts_a_matching_key_and_signature()
    {
        Assert.True(await ErasureProofVerifier.VerifyAsync(Proof("identity-key-1"), _fixedSignature, new EchoSigner("identity-key-1"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Verify_rejects_a_proof_that_names_another_key_version()
    {
        Assert.False(await ErasureProofVerifier.VerifyAsync(Proof("identity-key-1"), _fixedSignature, new EchoSigner("identity-key-2"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Verify_rejects_a_signature_the_signer_does_not_accept()
    {
        Assert.False(await ErasureProofVerifier.VerifyAsync(Proof("identity-key-1"), [9, 9, 9, 9], new EchoSigner("identity-key-1"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Verify_passes_the_named_key_id_and_the_proof_canonical_bytes_to_the_signer()
    {
        var proof = Proof("identity-key-1");
        var recorder = new EchoSigner("identity-key-1");

        await ErasureProofVerifier.VerifyAsync(proof, _fixedSignature, recorder, TestContext.Current.CancellationToken);

        Assert.Equal("identity-key-1", recorder.LastVerifiedKeyId);
        Assert.Equal(proof.SignedBytes(), recorder.LastVerified);
    }
}
