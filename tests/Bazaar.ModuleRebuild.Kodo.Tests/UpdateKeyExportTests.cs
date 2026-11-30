using System.Text.Json;
using Bazaar.ModuleRebuild.Kodo;
using Cdax.Identity.Signing;
using Xunit;

namespace Bazaar.ModuleRebuild.Kodo.Tests;

public sealed class UpdateKeyExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("export").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Keys(SigningKeyInfo? info) : ISigningKeyService
    {
        public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct) =>
            info is null ? throw new SigningKeyException(SigningFailure.NoSuchKey) : Task.FromResult(info);

        public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct) => throw new InvalidOperationException("must never create");

        public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();

        public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Writes_the_public_half_and_never_creates_a_key_when_none_exists()
    {
        var path = Path.Combine(_dir, "update-key.json");
        var ct = TestContext.Current.CancellationToken;

        Assert.False(await UpdateKeyExport.WriteAsync(new Keys(null), "identity-update", path, ct));
        Assert.False(File.Exists(path));

        var info = new SigningKeyInfo("update", 1, SigningAlgorithm.EcdsaP256Sha256, [1, 2, 3], new string('a', 64), DateTimeOffset.UnixEpoch, null);
        Assert.True(await UpdateKeyExport.WriteAsync(new Keys(info), "identity-update", path, ct));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal("identity-update", doc.RootElement.GetProperty("keyId").GetString());
        Assert.Equal(Convert.ToBase64String([1, 2, 3]), doc.RootElement.GetProperty("publicKey").GetString());
        Assert.Equal(new string('a', 64), doc.RootElement.GetProperty("fingerprint").GetString());
    }
}
