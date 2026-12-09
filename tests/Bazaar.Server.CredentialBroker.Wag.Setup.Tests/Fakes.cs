using System.Security.Cryptography;
using Bazaar.Server.Security.Audit;
using Cdax.Identity.Signing;
using Cdax.Setup;

namespace Bazaar.Server.CredentialBroker.Wag.Setup.Tests;

/// <summary>An in-memory signing service: one ES256 key per purpose. It has no member that returns a private key, like the real one.</summary>
internal sealed class FakeKeys : ISigningKeyService, IDisposable
{
    private readonly Dictionary<string, ECDsa> _keys = [];

    public int Creates { get; private set; }

    public ECDsa Existing(string purpose) => _keys[purpose];

    public void Seed(string purpose) => _keys[purpose] = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct)
    {
        Creates++;
        Seed(purpose);
        return GetPublicKeyAsync(purpose, actor, ct);
    }

    public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct)
    {
        if (!_keys.TryGetValue(purpose, out var key))
        {
            throw new SigningKeyException(SigningFailure.NoSuchKey);
        }

        var spki = key.ExportSubjectPublicKeyInfo();
        return Task.FromResult(new SigningKeyInfo(purpose, 1, SigningAlgorithm.EcdsaP256Sha256, spki, Convert.ToHexStringLower(SHA256.HashData(spki)), DateTimeOffset.UnixEpoch, null));
    }

    public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();

    public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct) => throw new NotSupportedException();

    public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) => throw new NotSupportedException();

    public void Dispose()
    {
        foreach (var k in _keys.Values)
        {
            k.Dispose();
        }
    }
}

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal static class Plans
{
    public static SetupPlan With(params (string Key, string Json)[] settings)
    {
        var plan = new SetupPlan();
        foreach (var (key, json) in settings)
        {
            plan.Settings[key] = System.Text.Json.JsonElement.Parse(json);
        }

        return plan;
    }

    public static SetupApplyContext Context(string hash = "h1") =>
        new(hash, SetupEntryPath.Wizard, "operator", null, null, null!, []);
}
