using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class TrustedKeysFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tk").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static (byte[] Spki, string Fingerprint) NewKey()
    {
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = k.ExportSubjectPublicKeyInfo();
        return (spki, Convert.ToHexStringLower(SHA256.HashData(spki)));
    }

    private static readonly DateTimeOffset _from = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset _to = DateTimeOffset.UnixEpoch.AddYears(50);

    [Fact]
    public void Adds_a_key_keeps_the_others_and_replaces_the_same_id()
    {
        var path = Path.Combine(_dir, "keys.json");
        var a = NewKey();
        var b = NewKey();
        var c = NewKey();

        Assert.Null(TrustedKeysFile.AddOrReplace(path, "a", a.Spki, a.Fingerprint, _from, _to));
        Assert.Null(TrustedKeysFile.AddOrReplace(path, "b", b.Spki, b.Fingerprint, _from, _to));
        Assert.Null(TrustedKeysFile.AddOrReplace(path, "a", c.Spki, c.Fingerprint, _from, _to));

        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var keys = doc.RootElement.GetProperty("keys").EnumerateArray().ToDictionary(k => k.GetProperty("keyId").GetString()!, k => k.GetProperty("publicKey").GetString());
        Assert.Equal(2, keys.Count);
        Assert.Equal(Convert.ToBase64String(c.Spki), keys["a"]);
        Assert.Equal(Convert.ToBase64String(b.Spki), keys["b"]);
        Assert.NotNull(TrustRootLoader.Load(path));
    }

    [Fact]
    public void A_wrong_fingerprint_a_bad_key_or_a_malformed_file_writes_nothing()
    {
        var path = Path.Combine(_dir, "keys.json");
        var a = NewKey();

        Assert.NotNull(TrustedKeysFile.AddOrReplace(path, "a", a.Spki, new string('0', 64), _from, _to));
        Assert.NotNull(TrustedKeysFile.AddOrReplace(path, "a", [1, 2, 3], Convert.ToHexStringLower(SHA256.HashData([1, 2, 3])), _from, _to));
        Assert.NotNull(TrustedKeysFile.AddOrReplace(path, "", a.Spki, a.Fingerprint, _from, _to));
        Assert.False(File.Exists(path));
        File.WriteAllText(path, "not json");
        Assert.NotNull(TrustedKeysFile.AddOrReplace(path, "a", a.Spki, a.Fingerprint, _from, _to));
        Assert.Equal("not json", File.ReadAllText(path));
    }

    [Fact]
    public void The_command_reads_the_export_file_and_checks_the_typed_fingerprint()
    {
        var a = NewKey();
        var export = Path.Combine(_dir, "export.json");
        File.WriteAllText(export, JsonSerializer.Serialize(new { keyId = "x", publicKey = Convert.ToBase64String(a.Spki), fingerprint = a.Fingerprint }));
        var keys = Path.Combine(_dir, "keys.json");

        Assert.Equal(1, TrustedKeysFile.Run(["--file", keys, "--key-id", "identity-update", "--public-key-file", export, "--expect-fingerprint", new string('1', 64)], TextWriter.Null));
        Assert.Equal(0, TrustedKeysFile.Run(["--file", keys, "--key-id", "identity-update", "--public-key-file", export, "--expect-fingerprint", a.Fingerprint], TextWriter.Null));
        Assert.Equal(64, TrustedKeysFile.Run(["--file", keys], TextWriter.Null));
        Assert.Equal(65, TrustedKeysFile.Run(["--file", keys, "--key-id", "k", "--public-key-file", Path.Combine(_dir, "none.json"), "--expect-fingerprint", a.Fingerprint], TextWriter.Null));
    }
}
