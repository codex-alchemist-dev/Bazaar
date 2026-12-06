using Bazaar.Server.Skimmer.Shadow;

namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>
/// The live per-agent consumer (doc 13, "Placement" steps 2 to 5): the same read, rules, score and record loop as
/// <see cref="ShadowConsumer"/>, then the <see cref="PromotionPolicy"/>, and a wake written through the <see cref="IPromotionSink"/> for
/// every decision that wakes. It runs only when <see cref="PromotionGuard"/> allows live promotion; the host never calls it otherwise.
/// <para>
/// Order matters for the invariant that nothing is dropped: the wake is written first and the decision recorded after, so a failed write
/// leaves the cursor where it was and the next pass decides the message again (a repeated wake is a no-op in the inbox).
/// </para>
/// </summary>
public sealed class PromotionConsumer(
    ShadowGate gate,
    IShadowMessageSource source,
    IShadowDecisionStore store,
    PromotionPolicy policy,
    IPromotionSettingsProvider settingsProvider,
    IPromotionSink sink,
    PromotionGuard guard,
    string? scorerModelId = null)
{
    /// <summary>True when live promotion is allowed right now (<see cref="PromotionGuard"/>). The host runs this consumer only then.</summary>
    public ValueTask<bool> IsLiveAsync(CancellationToken ct) => guard.AllowsLiveAsync(ct);

    /// <summary>Decides, wakes and records up to <paramref name="batchSize"/> pending messages of one GC. Returns how many were newly recorded.</summary>
    public async Task<int> RunOnceAsync(
        Guid gcId, ShadowAgentInfo agent, ShadowSettings settings, int queueDepthLimit, int batchSize, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        // Fail closed: this consumer acts only in defer mode, with a sink that can write, and only while the promotion gate passes.
        if (settings.Mode != SkimmerMode.Defer || !sink.IsAvailable || !await guard.AllowsLiveAsync(ct).ConfigureAwait(false))
        {
            return 0;
        }

        var promotion = await settingsProvider.GetAsync(agent.AgentId, ct).ConfigureAwait(false);
        var cursor = await store.LastDecidedSeqAsync(gcId, agent.AgentId, ct).ConfigureAwait(false);
        var pending = await source.ReadAfterAsync(gcId, agent, cursor, Math.Max(batchSize, queueDepthLimit + 1), ct).ConfigureAwait(false);
        var rulesOnly = pending.Count > queueDepthLimit;

        // The gate itself still computes the raw rules and scorer verdict as a shadow decision; the policy then decides what is allowed.
        var raw = settings with { Mode = SkimmerMode.Shadow };
        var recorded = 0;
        foreach (var item in pending.OrderBy(m => m.Message.Seq).Take(batchSize))
        {
            var decisions = await gate.DecideAsync(
                item.Message, [new ShadowAgent(item.Facts, agent.Profile)], raw, rulesOnly, ct).ConfigureAwait(false);
            foreach (var decision in decisions)
            {
                var outcome = await policy.ApplyAsync(decision, promotion, ct).ConfigureAwait(false);
                if (outcome.Wake is { } wake)
                {
                    await sink.WakeAsync(wake, ct).ConfigureAwait(false);
                }

                if (await store.RecordAsync(outcome.Final, scorerModelId, ct).ConfigureAwait(false))
                {
                    recorded++;
                }
            }
        }

        return recorded;
    }
}

/// <summary>The stand-in while no inbox is registered: it cannot wake anything, and says so.</summary>
public sealed class UnavailablePromotionSink : IPromotionSink
{
    /// <summary>The shared instance.</summary>
    public static UnavailablePromotionSink Instance { get; } = new();

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public Task<bool> WakeAsync(PromotionWake wake, CancellationToken ct) =>
        Task.FromException<bool>(new InvalidOperationException("No inbox is registered, so the Skimmer cannot wake an agent."));
}
