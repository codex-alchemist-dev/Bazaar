using Bazaar.Server.Skimmer.Shadow;

namespace Bazaar.Server.Gc.Skimmer;

/// <summary>What the host passes the shadow consumers: the gate settings and the two limits (doc 13, "Settings").</summary>
/// <param name="Settings">The gate settings (<c>skimmer.mode</c> and the rest).</param>
/// <param name="QueueDepthLimit"><c>skimmer.queue_depth_limit</c>: above this many pending messages the consumer uses the rules only.</param>
/// <param name="BatchSize">How many messages one run decides.</param>
/// <param name="MaxPendingGcs">How many distinct GCs may wait for a pass.</param>
/// <param name="ForcedWakeSweepSeconds">How often the forced-wake sweep runs (it only acts while live promotion is allowed).</param>
public sealed record GcShadowConsumerOptions(ShadowSettings Settings, int QueueDepthLimit = 200, int BatchSize = 50, int MaxPendingGcs = 4096, int ForcedWakeSweepSeconds = 60);
