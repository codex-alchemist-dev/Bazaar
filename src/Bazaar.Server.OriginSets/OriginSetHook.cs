using Bazaar.Server.Browser.Abstractions;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.OriginSets;

/// <summary>
/// The doc 59 section 5 origin-set check, a Platform-tier hook in the tool-hook chain (doc 80 section 6.4a). After a browser tool returned, the
/// domain of what the model saw joins the session's read set. Before a write, the target domain must be in the write set unless every read domain
/// is also in it; otherwise the write is a finding: audited and counted in shadow, refused for anonymous pool browsers and asked for account
/// profiles in enforce. It only adds a restriction. The domain comes from the server's classification of the request, never from page text.
/// </summary>
public sealed class OriginSetHook(
    IEnumerable<IBrowserToolClassifier> classifiers,
    IOriginSetStore store,
    IRegistrableDomainResolver domains,
    IOriginSetOptionsSource options,
    IOriginSetViolationSink? sink = null) : IPreToolHook, IPostToolHook
{
    /// <summary>The hook id, also used as the <see cref="HookRequirement"/> id.</summary>
    public const string HookId = "doc59.origin-sets";

    private readonly IBrowserToolClassifier[] _classifiers = classifiers.ToArray();

    /// <inheritdoc />
    public string Id => HookId;

    /// <inheritdoc />
    public HookTier Tier => HookTier.Platform;

    /// <inheritdoc />
    public async ValueTask<HookDecision> OnCallAsync(HookCallContext context, CancellationToken cancellationToken)
    {
        var (mode, account) = await options.GetAsync(cancellationToken).ConfigureAwait(false);
        if (mode == OriginSetMode.Off || await ClassifyAsync(context, null, cancellationToken).ConfigureAwait(false) is not { Kind: BrowserActionKind.Write } action)
        {
            return HookDecision.Allowed;
        }

        var target = domains.Resolve(action.Host);
        var sets = store.GetSets(action.SessionKey);
        if (sets.Write.Contains(target))
        {
            return HookDecision.Allowed;
        }

        var unrelated = sets.Read.Where(d => !sets.Write.Contains(d)).Order(StringComparer.Ordinal).ToList();
        if (unrelated.Count == 0 && !sets.Overflowed)
        {
            return HookDecision.Allowed;
        }

        if (sink is not null)
        {
            try
            {
                await sink.RecordAsync(new OriginSetViolation(context.AgentId, context.SessionId, action.SessionKey, target, unrelated.Take(10).ToList(), mode, action.Profile), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A recorder fault never changes the outcome.
            }
        }

        var reason = $"origin_set_cross_write:{target}";
        if (mode == OriginSetMode.Shadow)
        {
            return HookDecision.Note(reason);
        }

        return action.Profile == BrowserProfileClass.Account && account == AccountCrossOriginWrite.Ask ? HookDecision.Ask(reason) : HookDecision.Deny(reason);
    }

    /// <inheritdoc />
    public async ValueTask<HookDecision> OnResultAsync(HookResultContext context, CancellationToken cancellationToken)
    {
        var (mode, _) = await options.GetAsync(cancellationToken).ConfigureAwait(false);
        if (mode == OriginSetMode.Off)
        {
            return HookDecision.Allowed;
        }

        if (await ClassifyAsync(context.Call, context.ResultJson, cancellationToken).ConfigureAwait(false) is { Kind: BrowserActionKind.Read } action)
        {
            store.AddRead(action.SessionKey, domains.Resolve(action.Host));
        }

        return HookDecision.Allowed;
    }

    private async ValueTask<BrowserAction?> ClassifyAsync(HookCallContext context, string? result, CancellationToken cancellationToken)
    {
        foreach (var classifier in _classifiers)
        {
            if (await classifier.ClassifyAsync(context, result, cancellationToken).ConfigureAwait(false) is { } action)
            {
                return action;
            }
        }

        return null;
    }
}
