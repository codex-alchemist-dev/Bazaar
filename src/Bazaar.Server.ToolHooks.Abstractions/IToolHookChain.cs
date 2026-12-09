using System.Text.Json;

namespace Bazaar.Server.ToolHooks;

/// <summary>The chain's combined answer for one call, before the tool runs.</summary>
/// <param name="Verdict">Only <see cref="HookVerdict.Allow"/>, <see cref="HookVerdict.Ask"/> or <see cref="HookVerdict.Deny"/>.</param>
/// <param name="Reason">Reason of the deciding hook.</param>
/// <param name="HookId">Id of the deciding hook, or null for Allow.</param>
/// <param name="Tier">Tier of the deciding hook.</param>
/// <param name="ModifiedArguments">Narrowed arguments when a hook modified the call. Already checked to narrow the original.</param>
/// <param name="ModifiedBy">Id of the hook that made the last modification.</param>
public sealed record HookCallOutcome(HookVerdict Verdict, string Reason, string? HookId, HookTier? Tier, JsonElement? ModifiedArguments = null, string? ModifiedBy = null)
{
    /// <summary>No hook objected and nothing changed.</summary>
    public static HookCallOutcome Allowed { get; } = new(HookVerdict.Allow, "allow", null, null);
}

/// <summary>The chain's combined answer for one result.</summary>
/// <param name="Withheld">The result must not reach the session (a hook denied it, asked, or failed).</param>
/// <param name="Reason">Reason.</param>
/// <param name="HookId">Deciding hook id, if any.</param>
/// <param name="RedactedResult">The redacted result text when a hook narrowed it.</param>
public sealed record HookResultOutcome(bool Withheld, string Reason, string? HookId, string? RedactedResult = null)
{
    /// <summary>Nothing changed.</summary>
    public static HookResultOutcome Unchanged { get; } = new(false, "allow", null);
}

/// <summary>
/// The tighten-only chain (doc 80 section 6.4a). <c>ToolDispatcher</c> calls it after the policy engine and before the tool, and again
/// after the tool returned. A dispatcher built without a chain skips both stages.
/// </summary>
public interface IToolHookChain
{
    /// <summary>Runs the before-hooks and the rules. Never throws for a hook fault: a fault is a Deny.</summary>
    ValueTask<HookCallOutcome> EvaluateCallAsync(HookCallContext context, CancellationToken cancellationToken);

    /// <summary>Runs the after-hooks. A fault withholds the result.</summary>
    ValueTask<HookResultOutcome> EvaluateResultAsync(HookResultContext context, CancellationToken cancellationToken);
}
