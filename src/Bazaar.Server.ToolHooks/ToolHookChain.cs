using System.Text.Json;
using Bazaar.Server.Security.Policy;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ToolHooks;

/// <summary>
/// The tighten-only hook chain (doc 80 section 6.4a). Stateless apart from the counters, so any number of calls run through it at once.
/// </summary>
/// <remarks>
/// Order: Platform, Company, Agent; inside a tier the built-in step (mode, install rules or agent rules) runs first, then registered hooks
/// in registration order. The first Deny stops the chain. A hook that throws, times out or returns null is a Deny for that call. When a hook
/// modified the arguments, every hook runs again on the new arguments and may not modify again, so a narrowing can never slip past an
/// earlier hook. The chain does not change the policy engine's decision; the caller combines them and re-runs the policy on modified arguments.
/// </remarks>
public sealed partial class ToolHookChain : IToolHookChain
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Tool hook {HookId} noted a call to {Tool}.")]
    private static partial void LogNote(ILogger logger, string hookId, string tool);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool hook {HookId} failed with {ExceptionType}; the call is denied.")]
    private static partial void LogFault(ILogger logger, string hookId, string exceptionType);

    private readonly IPreToolHook[] _pre;
    private readonly IPostToolHook[] _post;
    private readonly IToolHookConfigSource _config;
    private readonly ToolHookMetrics _metrics;
    private readonly Func<CapabilityRegistry?> _capabilities;
    private readonly IAgentToolHookSource[] _agentSources;
    private readonly ILogger? _log;

    /// <summary>Builds the chain. Throws when a declared requirement has no matching hook (a start-up failure for that tier).</summary>
    /// <exception cref="InvalidOperationException">A required hook is not loaded.</exception>
    public ToolHookChain(
        IEnumerable<IPreToolHook> preHooks,
        IEnumerable<IPostToolHook> postHooks,
        IToolHookConfigSource config,
        ToolHookMetrics? metrics = null,
        Func<CapabilityRegistry?>? capabilities = null,
        IEnumerable<IAgentToolHookSource>? agentSources = null,
        IEnumerable<HookRequirement>? requirements = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(preHooks);
        ArgumentNullException.ThrowIfNull(postHooks);
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _metrics = metrics ?? new ToolHookMetrics();
        _capabilities = capabilities ?? (() => null);
        _agentSources = agentSources?.ToArray() ?? [];
        _log = logger;
        _pre = preHooks.OrderBy(h => h.Tier).ToArray();
        _post = postHooks.OrderBy(h => h.Tier).ToArray();

        foreach (var hook in _pre.Select(h => (h.Id, h.Tier)).Concat(_post.Select(h => (h.Id, h.Tier))))
        {
            if (string.IsNullOrWhiteSpace(hook.Id) || !Enum.IsDefined(hook.Tier))
            {
                throw new InvalidOperationException("A tool hook must have a non-blank id and a defined tier.");
            }
        }

        foreach (var need in requirements ?? [])
        {
            if (!_pre.Any(h => h.Id == need.HookId && h.Tier == need.Tier) && !_post.Any(h => h.Id == need.HookId && h.Tier == need.Tier))
            {
                throw new InvalidOperationException($"The required {need.Tier}-tier tool hook '{need.HookId}' is not loaded, so tool calls cannot start.");
            }
        }
    }

    /// <summary>Counters for the health report.</summary>
    public ToolHookMetrics Metrics => _metrics;

    /// <summary>How many before-hooks and after-hooks each tier has loaded.</summary>
    public IReadOnlyDictionary<HookTier, int> HookCountsByTier =>
        Enum.GetValues<HookTier>().ToDictionary(t => t, t => _pre.Count(h => h.Tier == t) + _post.Count(h => h.Tier == t));

    /// <inheritdoc />
    public async ValueTask<HookCallOutcome> EvaluateCallAsync(HookCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.PolicyDecision.Outcome == PolicyOutcome.Deny)
        {
            return Refuse("policy_denied", "policy", null);
        }

        var cfg = await ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var agent = await ReadAgentAsync(context.AgentId, cancellationToken).ConfigureAwait(false);
        var ctx = context.Capability is null && _capabilities()?.TryGet(context.Tool, out var cap) == true ? context with { Capability = cap } : context;

        var first = await RunAsync(ctx, cfg, agent, allowModify: true, cancellationToken).ConfigureAwait(false);
        if (first.Verdict == HookVerdict.Deny || first.ModifiedArguments is not { } modified)
        {
            return first;
        }

        var verify = await RunAsync(ctx with { Arguments = modified }, cfg, agent, allowModify: false, cancellationToken).ConfigureAwait(false);
        if (verify.Verdict == HookVerdict.Deny)
        {
            return verify;
        }

        var winner = verify.Verdict == HookVerdict.Ask || first.Verdict != HookVerdict.Ask ? verify : first;
        return winner with { ModifiedArguments = modified, ModifiedBy = first.ModifiedBy };
    }

    private async ValueTask<HookCallOutcome> RunAsync(HookCallContext ctx, ToolHookConfig cfg, AgentToolHookConfig? agent, bool allowModify, CancellationToken ct)
    {
        var agentRules = agent?.Rules.Where(r => r.Effect != HookRuleEffect.Allow).ToArray() ?? [];
        var mode = Stricter(cfg.Mode, agent?.Mode);
        var allRules = cfg.CompanyRules.Concat(agentRules).ToArray();

        HookCallOutcome? ask = null;
        var current = ctx;
        JsonElement? modifiedArgs = null;
        string? modifiedBy = null;

        foreach (var tier in Enum.GetValues<HookTier>())
        {
            // The built-in step of the tier.
            HookDecision builtin;
            string builtinId;
            switch (tier)
            {
                case HookTier.Platform:
                    builtinId = "toolhooks.mode";
                    builtin = ModeDecision(mode, current, allRules);
                    break;
                case HookTier.Company:
                    (builtinId, builtin) = RuleDecision("toolhooks.rule.company", cfg.CompanyRules, current);
                    break;
                default:
                    (builtinId, builtin) = RuleDecision("toolhooks.rule.agent", agentRules, current);
                    break;
            }

            var step = Apply(builtinId, tier, builtin, ref ask, ref current, ref modifiedArgs, ref modifiedBy, allowModify);
            if (step is not null)
            {
                return step;
            }

            foreach (var hook in _pre.Where(h => h.Tier == tier))
            {
                var decision = await InvokeAsync(hook.Id, token => hook.OnCallAsync(current, token), cfg.HookTimeout, ct).ConfigureAwait(false);
                step = Apply(hook.Id, tier, decision, ref ask, ref current, ref modifiedArgs, ref modifiedBy, allowModify);
                if (step is not null)
                {
                    return step;
                }
            }
        }

        var result = ask ?? HookCallOutcome.Allowed;
        return modifiedArgs is { } args ? result with { ModifiedArguments = args, ModifiedBy = modifiedBy } : result;
    }

    /// <summary>Folds one decision into the running answer. Returns a final outcome only for a Deny.</summary>
    private HookCallOutcome? Apply(
        string hookId,
        HookTier tier,
        HookDecision decision,
        ref HookCallOutcome? ask,
        ref HookCallContext current,
        ref JsonElement? modifiedArgs,
        ref string? modifiedBy,
        bool allowModify)
    {
        switch (decision.Verdict)
        {
            case HookVerdict.Allow:
                return null;
            case HookVerdict.Note:
                _metrics.Record(hookId, HookVerdict.Note);
                if (_log is not null)
                {
                    LogNote(_log, hookId, current.Tool);
                }

                return null;
            case HookVerdict.Ask:
                _metrics.Record(hookId, HookVerdict.Ask);
                ask ??= new HookCallOutcome(HookVerdict.Ask, Trim(decision.Reason), hookId, tier);
                return null;
            case HookVerdict.Modify:
                if (!allowModify)
                {
                    return Refuse("modify_unstable", hookId, tier);
                }

                if (decision.ModifiedArguments is not { } narrowed)
                {
                    return Refuse("modify_without_arguments", hookId, tier);
                }

                if (narrowed.GetRawText() == current.Arguments.GetRawText())
                {
                    return null;
                }

                if (!ArgumentNarrowing.IsNarrowing(current.Arguments, narrowed))
                {
                    return Refuse("modify_not_narrowing", hookId, tier);
                }

                _metrics.Record(hookId, HookVerdict.Modify);
                current = current with { Arguments = narrowed.Clone() };
                modifiedArgs = current.Arguments;
                modifiedBy = hookId;
                return null;
            default:
                return Refuse(Trim(decision.Reason), hookId, tier);
        }
    }

    private HookCallOutcome Refuse(string reason, string hookId, HookTier? tier)
    {
        _metrics.Record(hookId, HookVerdict.Deny);
        return new HookCallOutcome(HookVerdict.Deny, reason, hookId, tier);
    }

    private static HookDecision ModeDecision(ToolHookMode mode, HookCallContext ctx, IReadOnlyList<HookRule> rules)
    {
        var read = ctx.Capability?.Class == CapabilityClass.Read;
        switch (mode)
        {
            case ToolHookMode.Plan:
                return read ? HookDecision.Allowed : HookDecision.Deny("mode_plan");
            case ToolHookMode.AskAll:
                if (read || RuleEvaluator.Match(rules, ctx)?.Effect == HookRuleEffect.Allow)
                {
                    return HookDecision.Allowed;
                }

                return HookDecision.Ask("mode_ask_all");
            default:
                return HookDecision.Allowed;
        }
    }

    private static (string Id, HookDecision Decision) RuleDecision(string id, IReadOnlyList<HookRule> rules, HookCallContext ctx)
    {
        if (RuleEvaluator.Match(rules, ctx) is not { } hit)
        {
            return (id, HookDecision.Allowed);
        }

        var ruleId = $"{id}[{hit.Index}]";
        return hit.Effect switch
        {
            HookRuleEffect.Deny => (ruleId, HookDecision.Deny("rule_deny")),
            HookRuleEffect.Ask => (ruleId, HookDecision.Ask("rule_ask")),
            _ => (ruleId, HookDecision.Allowed),
        };
    }

    private static ToolHookMode Stricter(ToolHookMode a, ToolHookMode? b) =>
        b is { } other && Rank(other) > Rank(a) ? other : a;

    private static int Rank(ToolHookMode mode) => mode switch
    {
        ToolHookMode.Plan => 2,
        ToolHookMode.AskAll => 1,
        _ => 0,
    };

    private async ValueTask<ToolHookConfig> ReadConfigAsync(CancellationToken ct)
    {
        try
        {
            return await _config.GetAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolHookConfig.FailClosed;
        }
    }

    private async ValueTask<AgentToolHookConfig?> ReadAgentAsync(string agentId, CancellationToken ct)
    {
        ToolHookMode? mode = null;
        var rules = new List<HookRule>();
        var any = false;
        foreach (var source in _agentSources)
        {
            AgentToolHookConfig? one;
            try
            {
                one = await source.GetAsync(agentId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An unreadable agent source tightens: this call asks for approval unless a stricter mode already applies.
                one = new AgentToolHookConfig(ToolHookMode.AskAll, []);
            }

            if (one is null)
            {
                continue;
            }

            any = true;
            mode = one.Mode is { } m && (mode is null || Rank(m) > Rank(mode.Value)) ? m : mode;
            rules.AddRange(one.Rules);
        }

        return any ? new AgentToolHookConfig(mode, rules) : null;
    }

    /// <inheritdoc />
    public async ValueTask<HookResultOutcome> EvaluateResultAsync(HookResultContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_post.Length == 0)
        {
            return HookResultOutcome.Unchanged;
        }

        var cfg = await ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var current = context.ResultJson;
        var changed = false;
        foreach (var hook in _post)
        {
            var decision = await InvokeAsync(hook.Id, token => hook.OnResultAsync(context with { ResultJson = current }, token), cfg.HookTimeout, cancellationToken).ConfigureAwait(false);
            switch (decision.Verdict)
            {
                case HookVerdict.Allow:
                    break;
                case HookVerdict.Note:
                    _metrics.Record(hook.Id, HookVerdict.Note);
                    break;
                case HookVerdict.Modify:
                    // Only a redaction or truncation: never longer than what the tool returned.
                    if (decision.RedactedResult is not { } redacted || !ArgumentNarrowing.IsNoLongerThan(current, redacted))
                    {
                        _metrics.Record(hook.Id, HookVerdict.Deny);
                        return new HookResultOutcome(true, "modify_not_narrowing", hook.Id);
                    }

                    _metrics.Record(hook.Id, HookVerdict.Modify);
                    current = redacted.GetRawText();
                    changed = true;
                    break;
                default:
                    // The call already ran, so an Ask cannot hold it back: the result is withheld, as for a Deny.
                    _metrics.Record(hook.Id, decision.Verdict == HookVerdict.Ask ? HookVerdict.Ask : HookVerdict.Deny);
                    return new HookResultOutcome(true, Trim(decision.Reason), hook.Id);
            }
        }

        return changed ? new HookResultOutcome(false, "modified", null, current) : HookResultOutcome.Unchanged;
    }

    private async ValueTask<HookDecision> InvokeAsync(string hookId, Func<CancellationToken, ValueTask<HookDecision>> call, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            var decision = await call(linked.Token).AsTask().WaitAsync(timeout, ct).ConfigureAwait(false);
            if (decision is null)
            {
                _metrics.Record(hookId, HookVerdict.Deny);
                return HookDecision.Deny("hook_null");
            }

            if (!Enum.IsDefined(decision.Verdict))
            {
                _metrics.Record(hookId, HookVerdict.Deny);
                return HookDecision.Deny("hook_bad_verdict");
            }

            return decision;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _metrics.Record(hookId, HookVerdict.Deny);
            return HookDecision.Deny("hook_timeout");
        }
        catch (Exception ex)
        {
            if (_log is not null)
            {
                LogFault(_log, hookId, ex.GetType().Name);
            }

            _metrics.Record(hookId, HookVerdict.Deny);
            return HookDecision.Deny("hook_fault:" + ex.GetType().Name);
        }
    }

    private static string Trim(string? reason) => string.IsNullOrEmpty(reason) ? "hook" : reason.Length <= 200 ? reason : reason[..200];
}
