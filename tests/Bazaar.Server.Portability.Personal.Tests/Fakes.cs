using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;

namespace Bazaar.Server.Portability.Personal.Tests;

public sealed class FakeSource : IPersonalFieldSource
{
    public List<PersonalSubjectState> Subjects { get; } = [];

    public Dictionary<string, List<PersonalEnvelope>> Envelopes { get; } = [];

    public List<string> ReadFor { get; } = [];

    public Task<IReadOnlyList<PersonalSubjectState>> ListSubjectsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PersonalSubjectState>>([.. Subjects]);

    public Task<IReadOnlyList<PersonalEnvelope>> ReadEnvelopesAsync(string subjectId, CancellationToken ct)
    {
        ReadFor.Add(subjectId);
        return Task.FromResult<IReadOnlyList<PersonalEnvelope>>([.. Envelopes.GetValueOrDefault(subjectId) ?? []]);
    }
}

/// <summary>A real AES-GCM codec over in-memory per-person keys. It counts seals so a test can prove the export never created a key.</summary>
public sealed class FakeCodec : IGcBodyCodec
{
    private readonly Dictionary<Guid, byte[]> _keys = [];

    public int Seals { get; private set; }

    public int Opens { get; private set; }

    public Guid NewKey()
    {
        var id = Guid.CreateVersion7();
        _keys[id] = RandomNumberGenerator.GetBytes(32);
        return id;
    }

    public void Destroy(Guid keyId) => _keys[keyId] = [];

    public PersonalEnvelope Seal(string field, Guid keyId, string text)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(text);
        var ct = new byte[plain.Length + 16];
        using var aes = new AesGcm(_keys[keyId], 16);
        aes.Encrypt(nonce, plain, ct.AsSpan(0, plain.Length), ct.AsSpan(plain.Length), keyId.ToByteArray());
        return new PersonalEnvelope(field, keyId.ToString("D"), nonce, ct);
    }

    public ValueTask<MessageBody> SealAsync(Guid authorId, string text, CancellationToken ct)
    {
        Seals++;
        throw new InvalidOperationException("The export must never seal (create a key).");
    }

    public ValueTask<string?> OpenAsync(ReadOnlyMemory<byte> ciphertext, Guid keyId, ReadOnlyMemory<byte> nonce, CancellationToken ct)
    {
        Opens++;
        if (!_keys.TryGetValue(keyId, out var key))
            throw new InvalidOperationException("No such key.");
        if (key.Length == 0)
            return ValueTask.FromResult<string?>(null);
        var len = ciphertext.Length - 16;
        var plain = new byte[len];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce.Span, ciphertext.Span[..len], ciphertext.Span[len..], plain, keyId.ToByteArray());
        return ValueTask.FromResult<string?>(Encoding.UTF8.GetString(plain));
    }
}

public sealed class CapturingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
            throw new InvalidOperationException("audit down");
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

public sealed class TestSettingStore : ISettingStore
{
    public Dictionary<string, object> Values { get; } = [];

    public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
        Task.FromResult(Values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);

    public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bzr-export-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, recursive: true);
    }
}
