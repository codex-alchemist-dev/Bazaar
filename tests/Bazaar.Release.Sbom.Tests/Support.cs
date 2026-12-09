using System.Buffers.Binary;
using System.Security.Cryptography;
using Bazaar.UpdateFeed;

namespace Bazaar.Release.Sbom.Tests;

/// <summary>A test key and signer that writes the same envelope as Identity's update-feed signer. It is a test key only.</summary>
internal sealed class TestKeySigner : IUpdateFeedSigner
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    internal byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

    internal bool Refuse { get; set; }

    public Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default)
    {
        if (Refuse)
        {
            throw new UpdateFeedSigningException("refused");
        }

        var sig = _key.SignData(digest.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = new byte[6 + sig.Length];
        envelope[0] = 1;
        envelope[1] = 1;
        BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(2), 1);
        sig.CopyTo(envelope, 6);
        return Task.FromResult(new UpdateFeedSignature(envelope, Convert.ToHexStringLower(SHA256.HashData(PublicKey))));
    }
}

internal sealed class FakeGraph(params SbomComponent[] components) : IPackageGraphSource
{
    public ValueTask<IReadOnlyList<SbomComponent>> ReadAsync(CancellationToken cancellationToken = default) =>
        components.Length == 0 ? throw new SbomException("empty") : ValueTask.FromResult<IReadOnlyList<SbomComponent>>(components);
}

internal sealed class FakeAdvisories(params Advisory[] found) : IAdvisorySource
{
    public bool Down { get; set; }

    public ValueTask<IReadOnlyList<Advisory>> FindAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default) =>
        Down ? throw new SbomException("feed down") : ValueTask.FromResult<IReadOnlyList<Advisory>>(found);
}

internal static class Samples
{
    internal static readonly string Hash = Convert.ToBase64String(SHA512.HashData("x"u8.ToArray()));

    internal static SbomComponent Pkg(string name, string version, string? licence = "MIT") =>
        new(name, version, $"pkg:nuget/{name}@{version}", Hash, licence);

    internal static CycloneDxGenerator Generator(params SbomComponent[] components) => new(new FakeGraph(components), new SbomValidator());
}
