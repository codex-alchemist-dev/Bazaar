using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Tests.Gc;
using Cdax.Testing;

namespace Bazaar.WireProperties;

/// <summary>
/// Seeded property for the GC sequence on real PostgreSQL (docs/design/01 and 04; docs/design/34 L7, test-plan work package 10):
/// several writers append concurrently, some keys are retried at the same time from two writers, and afterwards the sequence is
/// gap-free, every retry answered with the original event, and no key was written twice.
/// </summary>
public sealed class RealPostgresSequenceProperties(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _author = new("00000000-0000-7000-8000-0000000000cc");

    [Fact]
    public async Task Concurrent_appends_and_retried_keys_leave_a_gap_free_sequence_and_one_event_per_key()
    {
        GcTestSkip.WithoutDatabase();
        foreach (var seed in PropertySeeds.All())
        {
            try
            {
                await OneRoundAsync(seed, TestContext.Current.CancellationToken);
            }
            catch
            {
                Console.Error.WriteLine($"Bazaar test failed: seed={seed}. Replay with {TestSeed.EnvironmentVariable}={seed}.");
                throw;
            }
        }
    }

    private async Task OneRoundAsync(TestSeed seed, CancellationToken ct)
    {
        var draw = new DeterministicIds(seed);
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new NoNotifier());
        var keys = 20 + draw.NextInt(60);
        // Each key is sent by one to three writers at once; the draw happens up front so the seeded stream is read from one thread.
        var senders = Enumerable.Range(0, keys).Select(k => (Key: $"k{k}", Copies: 1 + draw.NextInt(3))).ToArray();

        var results = await Task.WhenAll(senders.SelectMany(s => Enumerable.Range(0, s.Copies).Select(_ => Task.Run(async () =>
        {
            await Task.Yield();
            var r = await Retry.AsyncCall(() => writer.AppendAsync(GcTestData.System(gc, s.Key, _author), ct), ct);
            return (s.Key, r.Seq, r.EventId);
        }, CancellationToken.None))));

        // One event per key, and every copy of a key was answered with that one event.
        foreach (var group in results.GroupBy(r => r.Key))
        {
            Assert.Single(group.Select(r => r.Seq).Distinct());
            Assert.Single(group.Select(r => r.EventId).Distinct());
        }

        var head = await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT head_seq FROM gc WHERE gc_id = $1", gc), CancellationToken.None);
        Assert.Equal(keys, head);
        Assert.Equal(head, await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1", gc), CancellationToken.None));
        Assert.Equal(head, await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT count(DISTINCT seq) FROM gc_event WHERE gc_id = $1 AND seq BETWEEN 1 AND $2", gc, head), CancellationToken.None));
        Assert.Equal(keys, await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT count(DISTINCT client_msg_id) FROM gc_event WHERE gc_id = $1", gc), CancellationToken.None));
    }

    private sealed class NoNotifier : IGcNotifier
    {
        public void Notify(Guid gcId, long seq)
        {
        }
    }
}
