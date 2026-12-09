using System.Security.Cryptography;
using Cdax.Identity.Signing;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

/// <summary>An in-memory <see cref="ISigningKeyService"/> for tests: one ES256 key per purpose, never leaves the process.</summary>
internal sealed class InMemorySigningKeys : ISigningKeyService, IDisposable
{
    private readonly Dictionary<string, List<ECDsa>> _byPurpose = [];

    public List<string> SignedPurposes { get; } = [];

    public bool HasPurpose(string purpose) => _byPurpose.ContainsKey(purpose);

    public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct)
    {
        if (_byPurpose.ContainsKey(purpose))
        {
            throw new SigningKeyException(SigningFailure.AlreadyExists);
        }

        _byPurpose[purpose] = [ECDsa.Create(ECCurve.NamedCurves.nistP256)];
        return GetPublicKeyAsync(purpose, actor, ct);
    }

    public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct)
    {
        _byPurpose[purpose].Add(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        return GetPublicKeyAsync(purpose, actor, ct);
    }

    public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct)
    {
        SignedPurposes.Add(purpose);
        var keys = Find(purpose);
        var sig = keys[^1].SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return Task.FromResult(new SigningResult(purpose, keys.Count, SigningAlgorithm.EcdsaP256Sha256, sig));
    }

    public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct)
    {
        var keys = Find(purpose);
        return Task.FromResult(Info(purpose, keys.Count, keys[^1]));
    }

    public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) =>
        throw new NotSupportedException();

    public ECDsa Public(string purpose) => Find(purpose)[^1];

    public void Dispose()
    {
        foreach (var k in _byPurpose.Values.SelectMany(v => v))
        {
            k.Dispose();
        }
    }

    private List<ECDsa> Find(string purpose) =>
        _byPurpose.TryGetValue(purpose, out var keys) ? keys : throw new SigningKeyException(SigningFailure.NoSuchKey);

    private static SigningKeyInfo Info(string purpose, int version, ECDsa key) =>
        new(purpose, version, SigningAlgorithm.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo(), "fp", DateTimeOffset.UnixEpoch, null);
}
