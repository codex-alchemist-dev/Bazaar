using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>
/// The text-keyed re-wrap (the secret store's scope keys). Their associated data names the KEK id, so a move to a new KEK must unwrap
/// with the old id's data and wrap with the new one. Database-free.
/// </summary>
public sealed class KeyedRewrapTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemoryKeyedStore : IKekKeyedRewrapStore
    {
        public readonly List<KekKeyedWrapRecord> Rows = [];

        public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekKeyedWrapRecord>>(
                [.. Rows.Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0).OrderBy(r => r.Key, StringComparer.Ordinal).Take(limit)]);

        public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
        {
            var i = Rows.FindIndex(r => r.Key == key);
            if (i < 0 || !Rows[i].Wrapped.AsSpan().SequenceEqual(expected.Span))
            {
                return Task.FromResult(false);
            }

            Rows[i] = Rows[i] with { Wrapped = replacement.ToArray(), KekId = kekId };
            return Task.FromResult(true);
        }
    }

    private sealed class Audit : IKekAuditSink
    {
        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TestKek(string id) : IKekProvider
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public string KekId => id;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var body = new byte[dek.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(_key, 16);
            aes.Encrypt(nonce, dek.Span, body, tag, associatedData.Span);
            return ValueTask.FromResult(nonce.Concat(body).Concat(tag).ToArray());
        }

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            if (keyId != id)
            {
                throw new KekUnwrapException("Unknown KEK id.");
            }

            try
            {
                var w = wrappedDek.ToArray();
                var plain = new byte[w.Length - 28];
                using var aes = new AesGcm(_key, 16);
                aes.Decrypt(w.AsSpan(0, 12), w.AsSpan(12, w.Length - 28), w.AsSpan(w.Length - 16), plain, associatedData.Span);
                return ValueTask.FromResult(plain);
            }
            catch (CryptographicException ex)
            {
                throw new KekUnwrapException("Wrap does not match.", ex);
            }
        }
    }

    private static async Task<MemoryKeyedStore> SeedAsync(TestKek source, params string[] scopes)
    {
        var store = new MemoryKeyedStore();
        foreach (var scope in scopes)
        {
            var wrapped = await source.WrapAsync(RandomNumberGenerator.GetBytes(32), SecretScopeKeyAad.For(scope, source.KekId), Ct);
            store.Rows.Add(new KekKeyedWrapRecord(scope, source.KekId, wrapped, id => SecretScopeKeyAad.For(scope, id)));
        }

        return store;
    }

    [Fact]
    public async Task Scope_keys_move_to_the_target_and_open_under_the_new_kek_id_aad()
    {
        var source = new TestKek("kek-a");
        var target = new TestKek("kek-b");
        var store = await SeedAsync(source, "installation", "agent:alpha", "agent:beta");

        var report = await KekRewriter.RunAsync(source, target, [], [store], new Audit(), batchSize: 2, ct: Ct);

        Assert.True(report.Succeeded);
        Assert.Equal(3, report.Rewrapped);
        foreach (var row in store.Rows)
        {
            Assert.Equal("kek-b", row.KekId);
            Assert.Equal(32, (await target.UnwrapAsync("kek-b", row.Wrapped, SecretScopeKeyAad.For(row.Key, "kek-b"), Ct)).Length);
        }
    }

    [Fact]
    public async Task A_second_run_finds_everything_current()
    {
        var source = new TestKek("kek-a");
        var target = new TestKek("kek-b");
        var store = await SeedAsync(source, "installation", "agent:alpha");
        await KekRewriter.RunAsync(source, target, [], [store], new Audit(), ct: Ct);

        var rerun = await KekRewriter.RunAsync(source, target, [], [store], new Audit(), ct: Ct);

        Assert.True(rerun.Succeeded);
        Assert.Equal(0, rerun.Rewrapped);
        Assert.Equal(2, rerun.AlreadyCurrent);
    }

    [Fact]
    public async Task A_scope_key_that_opens_under_neither_kek_is_reported_by_key_and_left_alone()
    {
        var source = new TestKek("kek-a");
        var target = new TestKek("kek-b");
        var store = await SeedAsync(new TestKek("kek-a"), "installation");

        var report = await KekRewriter.RunAsync(source, target, [], [store], new Audit(), ct: Ct);

        Assert.False(report.Succeeded);
        Assert.Equal(["installation"], report.FailedKeys);
        Assert.Equal("kek-a", store.Rows[0].KekId);
    }
}
