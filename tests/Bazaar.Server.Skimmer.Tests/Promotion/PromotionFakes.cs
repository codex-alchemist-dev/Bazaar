using Bazaar.Server.Skimmer.Digest;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Shadow;

namespace Bazaar.Server.Tests.Skimmer.Promotion;

/// <summary>In-memory fakes and builders shared by the promotion tests (doc 13, "Modes" and "Scored cap").</summary>
internal static class PromotionFakes
{
    public static readonly Guid TestGc = Guid.Parse("0196a1f0-0000-7000-8000-000000000001");
    public static readonly Guid Ada = Guid.Parse("0196a1f0-0000-7000-8000-0000000000a1");
    public static readonly ShadowAgentInfo Agent = new(Ada, new AgentProfile(Ada, "ada", ["gc:build"]));

    public static FakeScorer Scorer(int n, int score) =>
        new(Enumerable.Range(0, n).Select(_ => FakeScorerStep.Returns([new RelevanceResult(Ada, Category.Chat, score)])));

    public static FakeScorer FailingScorer(int n) =>
        new(Enumerable.Range(0, n).Select(_ => FakeScorerStep.Throws(new InvalidOperationException("down"))));

    /// <summary>Messages 1..count; the seqs in <paramref name="mentionSeqs"/> mention the agent, the seqs in <paramref name="quarantinedSeqs"/> are quarantined.</summary>
    public sealed class MemSource(int count, long[]? mentionSeqs = null, long[]? quarantinedSeqs = null) : IShadowMessageSource
    {
        public Task<IReadOnlyList<ShadowMessage>> ReadAfterAsync(Guid gcId, ShadowAgentInfo agent, long afterSeq, int limit, CancellationToken ct)
        {
            IReadOnlyList<ShadowMessage> list = Enumerable.Range(1, count).Select(i => (long)i).Where(s => s > afterSeq).Take(limit)
                .Select(s => new ShadowMessage(
                    new GcMessageRef(gcId, s, "t", "member_human"),
                    new GcMessageFacts(
                        gcId, s, agent.AgentId, new HashSet<string>(["ada"]), mentionSeqs?.Contains(s) == true ? ["ada"] : [], false, false, false,
                        quarantinedSeqs?.Contains(s) == true)))
                .ToList();
            return Task.FromResult(list);
        }
    }

    public sealed class MemStore : IShadowDecisionStore
    {
        public Dictionary<long, GateDecision> Rows { get; } = [];

        public Task<long> LastDecidedSeqAsync(Guid gcId, Guid agentId, CancellationToken ct) =>
            Task.FromResult(Rows.Count == 0 ? 0L : Rows.Keys.Max());

        public Task<bool> RecordAsync(GateDecision decision, string? modelId, CancellationToken ct) =>
            Task.FromResult(Rows.TryAdd(decision.Seq, decision));
    }

    public sealed class MemSink : IPromotionSink
    {
        public List<PromotionWake> Wakes { get; } = [];

        public bool Available { get; set; } = true;

        public Exception? Fail { get; set; }

        public bool IsAvailable => Available;

        public Task<bool> WakeAsync(PromotionWake wake, CancellationToken ct)
        {
            if (Fail is not null)
            {
                return Task.FromException<bool>(Fail);
            }

            if (Wakes.Any(w => w.AgentId == wake.AgentId && w.GcId == wake.GcId && w.Seq == wake.Seq && w.Reason == wake.Reason))
            {
                return Task.FromResult(false);
            }

            Wakes.Add(wake);
            return Task.FromResult(true);
        }
    }

    /// <summary>A ledger that reports a fixed count and remembers what it was asked.</summary>
    public sealed class FixedLedger(int count) : IScoredWakeLedger
    {
        public List<(DateTimeOffset Since, bool ScoredOnly)> Asked { get; } = [];

        public Task<int> CountLiveWakesAsync(Guid agentId, DateTimeOffset since, bool scoredOnly, CancellationToken ct)
        {
            Asked.Add((since, scoredOnly));
            return Task.FromResult(count);
        }
    }

    /// <summary>A ledger that counts the live wakes in a <see cref="MemStore"/>, as the Postgres one counts <c>wake_decisions</c>.</summary>
    public sealed class StoreLedger(MemStore store) : IScoredWakeLedger
    {
        public Task<int> CountLiveWakesAsync(Guid agentId, DateTimeOffset since, bool scoredOnly, CancellationToken ct) =>
            Task.FromResult(store.Rows.Values.Count(d =>
                !d.Shadow && d.Decision == GateDecisions.Wake && (d.Path == GatePaths.Scored || (!scoredOnly && d.Path is GatePaths.Mention or GatePaths.Dm or GatePaths.Critical))));
    }

    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A curfew probe with a fixed answer (null is "unknown"), or one that throws.</summary>
    public sealed class FixedCurfew(bool? inCurfew, bool throws = false) : IAgentCurfewProbe
    {
        public int Asked { get; private set; }

        public Task<bool?> IsInCurfewAsync(Guid agentId, DateTimeOffset now, CancellationToken ct)
        {
            Asked++;
            return throws ? Task.FromException<bool?>(new InvalidOperationException("no schedule store")) : Task.FromResult(inCurfew);
        }
    }

    /// <summary>The probe most tests use: every agent is known to be outside its curfew.</summary>
    public static FixedCurfew Outside => new(false);

    public static Task<ShadowMetrics> Ready() =>
        Task.FromResult(new ShadowMetrics(200, 10, 9, 1, 0, 9000, 0, 150, true));

    public static Task<ShadowMetrics> NotReady() =>
        Task.FromResult(new ShadowMetrics(10, 1, 1, 0, 0, 10000, 0, 2000, false));

    public static ShadowSettings Defer(int threshold = 7000) => new(SkimmerMode.Defer, threshold);

    /// <summary>A guard for the given mode that reads these metrics; counts how often the report was read.</summary>
    public static (PromotionGuard Guard, Func<int> Reads) Guard(ShadowSettings settings, IPromotionSink? sink, Func<Task<ShadowMetrics>>? metrics)
    {
        var reads = 0;
        var guard = new PromotionGuard(
            settings,
            sink,
            metrics is null ? null : _ => { reads++; return metrics(); },
            cacheFor: TimeSpan.Zero);
        return (guard, () => reads);
    }
}
