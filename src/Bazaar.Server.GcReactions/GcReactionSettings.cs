using Cdax.Settings;

namespace Bazaar.Server.GcReactions;

/// <summary>
/// The <c>gc.reaction*</c> settings of docs/design/01 "Reactions" [PROPOSED, DECISIONS-LOG round 32]. Defaults are the doc defaults and equal
/// those of <see cref="GcReactionsOptions"/>, which stays the fallback when no settings store is registered.
/// </summary>
public static class GcReactionSettings
{
    /// <summary><c>gc.reactions_enabled</c>.</summary>
    public static readonly SettingKey<bool> EnabledKey = new(
        "gc.reactions_enabled", true, SettingScope.Install, SettingRole.Operator, "Whether members may react to messages with an emoji.");

    /// <summary><c>gc.reaction_emoji_max_bytes</c>.</summary>
    public static readonly SettingKey<int> EmojiMaxBytesKey = new(
        "gc.reaction_emoji_max_bytes", 32, SettingScope.Install, SettingRole.Operator, "The longest reaction emoji, in UTF-8 bytes (4 to 128).",
        validate: v => v is >= 4 and <= 128 ? null : "must be from 4 to 128");

    /// <summary><c>gc.reaction_max_distinct_per_message</c>.</summary>
    public static readonly SettingKey<int> MaxDistinctKey = new(
        "gc.reaction_max_distinct_per_message", 20, SettingScope.Install, SettingRole.Operator, "How many different emoji one message may carry (1 to 100).",
        validate: v => v is >= 1 and <= 100 ? null : "must be from 1 to 100");

    /// <summary><c>gc.reaction_max_per_person_per_message</c>.</summary>
    public static readonly SettingKey<int> MaxPerPersonKey = new(
        "gc.reaction_max_per_person_per_message", 10, SettingScope.Install, SettingRole.Operator, "How many reactions one person may leave on one message (1 to 50).",
        validate: v => v is >= 1 and <= 50 ? null : "must be from 1 to 50");

    /// <summary><c>gc.reaction_rate_per_minute</c>.</summary>
    public static readonly SettingKey<int> RatePerMinuteKey = new(
        "gc.reaction_rate_per_minute", 30, SettingScope.Install, SettingRole.Operator, "Reaction requests one person may make in one GC per minute (1 to 600).",
        validate: v => v is >= 1 and <= 600 ? null : "must be from 1 to 600");

    /// <summary>Every reaction key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [EnabledKey, EmojiMaxBytesKey, MaxDistinctKey, MaxPerPersonKey, RatePerMinuteKey];

    /// <summary>
    /// The limits in force: the store's values when a store is registered, else <paramref name="fallback"/> (the configuration section).
    /// A store that cannot answer leaves the fallback, so a settings outage never turns a limit off.
    /// </summary>
    public static async ValueTask<GcReactionsOptions> EffectiveAsync(ISettingStore? store, GcReactionsOptions fallback, CancellationToken ct)
    {
        if (store is null)
            return fallback;
        try
        {
            return new GcReactionsOptions
            {
                ReactionsEnabled = await store.GetAsync(EnabledKey, cancellationToken: ct).ConfigureAwait(false),
                EmojiMaxBytes = await store.GetAsync(EmojiMaxBytesKey, cancellationToken: ct).ConfigureAwait(false),
                MaxDistinctPerMessage = await store.GetAsync(MaxDistinctKey, cancellationToken: ct).ConfigureAwait(false),
                MaxPerPersonPerMessage = await store.GetAsync(MaxPerPersonKey, cancellationToken: ct).ConfigureAwait(false),
                RatePerMinute = await store.GetAsync(RatePerMinuteKey, cancellationToken: ct).ConfigureAwait(false),
                ReplyMaxRows = fallback.ReplyMaxRows,
                TypingEnabled = fallback.TypingEnabled,
                TypingTtlS = fallback.TypingTtlS,
                TypingMinIntervalS = fallback.TypingMinIntervalS,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return fallback;
        }
    }
}

/// <summary>The reaction module's contribution to the settings registry the host composes.</summary>
public sealed class GcReactionSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => GcReactionSettings.All;
}
