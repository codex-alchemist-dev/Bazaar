using Bazaar.Server.Settings;
using Bazaar.Server.Skimmer.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>
/// The settings the live (promotion) path reads (doc 13, "Settings"). Defaults match the settings table. Nothing here turns promotion on:
/// <c>skimmer.mode</c> does, and only while <see cref="PromotionGuard"/> agrees.
/// </summary>
/// <param name="ScoredWakeCapPerHour">
/// <c>skimmer.scored_wake_cap_per_hour</c>, default 20. Zero or less allows no scored wake. The key is not in the settings registry yet
/// (doc 13 conflicts with doc 06 and doc 15 on its name), so it comes from <c>Bazaar:Skimmer:ScoredWakeCapPerHour</c> [PROPOSED].
/// </param>
/// <param name="MentionExemptFromScoredCap">
/// <c>skimmer.mention_exempt_from_scored_cap</c>, default true. When false the mention, DM and critical wakes count toward the cap and
/// are deferred over it.
/// </param>
/// <param name="OutagePolicy">
/// <c>skimmer.outage_policy</c>, default <see cref="SkimmerOutagePolicy.RulesOnly"/>. <see cref="SkimmerOutagePolicy.WakeAll"/> wakes every
/// agent for every message while the scorer is in a full outage (costlier; its write needs the owner's approval).
/// </param>
/// <param name="OutageFailureThreshold">
/// How many scorer calls in a row must fail before the scorer counts as being in a full outage, default 3 [PROPOSED: doc 13 says "a full
/// outage" and does not define it]. One success ends the outage. A value below 1 is read as 1.
/// </param>
/// <param name="ForcedWakeInCurfew">
/// <c>skimmer.forced_wake_in_curfew</c>, default false (agent scope). While false, a wake the Skimmer starts on its own (scored, outage,
/// forced) is not written for an agent in curfew, or one whose curfew cannot be read. Doc 09 owns availability.
/// </param>
/// <param name="ForcedWakeAfter">
/// <c>skimmer.forced_wake_after_minutes</c>, default 60 (install scope). A digest item still pending this long is woken on, whatever the
/// scorer said, so a deferral never hides a message for longer.
/// </param>
public sealed record PromotionSettings(
    int ScoredWakeCapPerHour = 20,
    bool MentionExemptFromScoredCap = true,
    SkimmerOutagePolicy OutagePolicy = SkimmerOutagePolicy.RulesOnly,
    int OutageFailureThreshold = 3,
    bool ForcedWakeInCurfew = false,
    TimeSpan? ForcedWakeAfter = null)
{
    /// <summary>The forced-wake age: 60 minutes unless set.</summary>
    public TimeSpan EffectiveForcedWakeAfter => ForcedWakeAfter is { } after && after > TimeSpan.Zero ? after : TimeSpan.FromMinutes(60);

    /// <summary>The window the cap counts over: one hour (doc 13: "per agent per hour").</summary>
    public static TimeSpan CapWindow { get; } = TimeSpan.FromHours(1);
}

/// <summary>Resolves <see cref="PromotionSettings"/> for an agent.</summary>
public interface IPromotionSettingsProvider
{
    /// <summary>The settings in force for the agent. Never throws: an unreadable setting falls back to its default.</summary>
    ValueTask<PromotionSettings> GetAsync(Guid agentId, CancellationToken ct);
}

/// <summary>
/// Reads the agent-scoped keys from the settings registry when a store is registered, and the rest from the config baseline. A store that
/// is missing or fails gives the doc defaults, which are the tightest values (the cap defaults to 20 and mentions stay exempt).
/// </summary>
public sealed class PromotionSettingsProvider(PromotionSettings baseline, ISettingStore? store = null) : IPromotionSettingsProvider
{
    /// <inheritdoc />
    public async ValueTask<PromotionSettings> GetAsync(Guid agentId, CancellationToken ct)
    {
        var result = baseline;
        if (store is null)
        {
            return result;
        }

        var scope = agentId.ToString("D");
        try
        {
            result = result with
            {
                MentionExemptFromScoredCap = await store.GetAsync(SkimmerSettings.MentionExemptFromScoredCapKey, scope, cancellationToken: ct).ConfigureAwait(false),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the baseline value: the doc default.
        }

        try
        {
            result = result with { ForcedWakeInCurfew = await store.GetAsync(SkimmerSettings.ForcedWakeInCurfewKey, scope, cancellationToken: ct).ConfigureAwait(false) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the baseline value: false, the doc default.
            result = result with { ForcedWakeInCurfew = false };
        }

        try
        {
            var minutes = await store.GetAsync(SkimmerSettings.ForcedWakeAfterMinutesKey, cancellationToken: ct).ConfigureAwait(false);
            result = result with { ForcedWakeAfter = TimeSpan.FromMinutes(minutes) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the baseline value: 60 minutes, the doc default.
        }

        try
        {
            result = result with { OutagePolicy = await store.GetAsync(SkimmerSettings.OutagePolicyKey, cancellationToken: ct).ConfigureAwait(false) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An unreadable policy is the safe one: rules only.
            result = result with { OutagePolicy = SkimmerOutagePolicy.RulesOnly };
        }

        return result;
    }
}
