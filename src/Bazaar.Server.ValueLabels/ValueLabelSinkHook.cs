using System.Text.Json;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.ValueLabels;

/// <summary>
/// The doc 15 "Value labels" sink check, a Platform-tier hook in the tool-hook chain (doc 80 section 6.4a). A value that is not trusted may not
/// be a high-impact argument. In <see cref="ValueLabelMode.Shadow"/> (the default) a finding is audited and counted and the call goes on. In
/// <see cref="ValueLabelMode.Enforce"/> it asks for owner approval, or refuses a tool no human may approve. It only ever adds a restriction.
/// </summary>
/// <remarks>
/// High impact means every leaf argument of a send, spend, push, merge, create-account, grant-scope, install-package or deploy tool, plus any
/// path a <see cref="SinkSpec"/> adds, minus the content and bounded paths a spec lists. A leaf is untrusted when any resolver says so; when
/// none knows the value it is untrusted only if the session is hard-tainted. The readers check (doc 15 "Readers", the DM privacy rule made per
/// value) runs on the same leaves: a value whose label restricts its readers may go only to a non-public destination whose principals are all
/// readers; an unknown destination is a finding, because it cannot be shown to be allowed. A value with no label, or readers "any", is not checked.
/// </remarks>
public sealed class ValueLabelSinkHook(
    IEnumerable<IValueLabelResolver> resolvers,
    IEnumerable<SinkSpec> sinks,
    IValueLabelModeSource mode,
    IValueLabelViolationSink? sink = null,
    IEnumerable<IToolDestinationResolver>? destinations = null) : IPreToolHook
{
    /// <summary>The hook id, also used as the <see cref="HookRequirement"/> id.</summary>
    public const string HookId = "doc15.value-labels";

    private const int _maxLeaves = 512;
    private const int _maxDepth = 8;

    private static readonly HashSet<CapabilityClass> _highImpactClasses =
    [
        CapabilityClass.Send, CapabilityClass.Spend, CapabilityClass.Push, CapabilityClass.Merge,
        CapabilityClass.CreateAccount, CapabilityClass.GrantScope, CapabilityClass.InstallPackage, CapabilityClass.Deploy,
    ];

    private readonly IValueLabelResolver[] _resolvers = resolvers.ToArray();
    private readonly IToolDestinationResolver[] _destinations = destinations?.ToArray() ?? [];
    private readonly Dictionary<string, SinkSpec> _sinks = sinks.ToDictionary(s => s.Tool, StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => HookId;

    /// <inheritdoc />
    public HookTier Tier => HookTier.Platform;

    /// <inheritdoc />
    public async ValueTask<HookDecision> OnCallAsync(HookCallContext context, CancellationToken cancellationToken)
    {
        var current = await mode.GetAsync(cancellationToken).ConfigureAwait(false);
        if (current == ValueLabelMode.Off || context.Capability is not { } capability)
        {
            // Without a registered capability the call is unclassified; the session-level rules still apply.
            return HookDecision.Allowed;
        }

        _sinks.TryGetValue(context.Tool, out var spec);
        var defaultClass = _highImpactClasses.Contains(capability.Class);
        if (!defaultClass && spec is not { HighImpactPaths.Count: > 0 })
        {
            return HookDecision.Allowed;
        }

        var hard = context.Taint.State == TaintState.Hard;
        var untrusted = new List<string>();
        var restricted = new List<string>();
        ToolDestination? destination = null;
        var destinationKnown = false;
        foreach (var (path, value) in Leaves(context.Arguments))
        {
            if (!IsHighImpact(path, defaultClass, spec) || (spec is not null && Covers(spec.ContentPaths, path)) || (spec is not null && Covers(spec.BoundedPaths, path)))
            {
                continue;
            }

            if (IsUntrusted(context, path, value, hard))
            {
                untrusted.Add(path);
            }

            if (RestrictedReaders(context, path, value) is { } readers)
            {
                if (!destinationKnown)
                {
                    destination = ResolveDestination(context);
                    destinationKnown = true;
                }

                if (!ReadersAllow(readers, destination))
                {
                    restricted.Add(path);
                }
            }
        }

        if (untrusted.Count == 0 && restricted.Count == 0)
        {
            return HookDecision.Allowed;
        }

        var reasons = new List<string>();
        if (untrusted.Count > 0)
        {
            await RecordAsync(context, untrusted, ValueLabelViolationKind.Integrity, current, cancellationToken).ConfigureAwait(false);
            reasons.Add("value_label_untrusted:" + string.Join(',', untrusted.Take(5)));
        }

        if (restricted.Count > 0)
        {
            await RecordAsync(context, restricted, ValueLabelViolationKind.Readers, current, cancellationToken).ConfigureAwait(false);
            reasons.Add("value_label_readers:" + string.Join(',', restricted.Take(5)));
        }

        var reason = string.Join(';', reasons);
        if (current == ValueLabelMode.Shadow)
        {
            return HookDecision.Note(reason);
        }

        return capability.Tier is ToolTier.HumanPerforms or ToolTier.Denied ? HookDecision.Deny(reason) : HookDecision.Ask(reason);
    }

    private async ValueTask RecordAsync(HookCallContext context, List<string> paths, ValueLabelViolationKind kind, ValueLabelMode mode, CancellationToken cancellationToken)
    {
        if (sink is null)
        {
            return;
        }

        try
        {
            await sink.RecordAsync(new ValueLabelViolation(context.AgentId, context.SessionId, context.Tool, paths, mode) { Kind = kind }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A recorder fault never changes the outcome (it could only loosen, never tighten).
        }
    }

    /// <summary>The readers of the value when any resolver restricts them, intersected over resolvers; null when none does (any reader).</summary>
    private HashSet<string>? RestrictedReaders(HookCallContext context, string path, JsonElement value)
    {
        HashSet<string>? readers = null;
        foreach (var resolver in _resolvers)
        {
            if (resolver.Resolve(context.SessionId, path, value) is { Readers: { } list })
            {
                if (readers is null)
                {
                    readers = new HashSet<string>(list, StringComparer.Ordinal);
                }
                else
                {
                    readers.IntersectWith(list);
                }
            }
        }

        return readers;
    }

    private ToolDestination? ResolveDestination(HookCallContext context)
    {
        foreach (var resolver in _destinations)
        {
            if (resolver.Resolve(context.SessionId, context.Tool, context.Arguments) is { } destination)
            {
                return destination;
            }
        }

        return null;
    }

    private static bool ReadersAllow(HashSet<string> readers, ToolDestination? destination) =>
        destination is { Public: false } && destination.Principals.Count > 0 && destination.Principals.All(readers.Contains);

    private static bool IsHighImpact(string path, bool defaultClass, SinkSpec? spec) =>
        defaultClass || (spec is not null && Covers(spec.HighImpactPaths, path));

    /// <summary>A path is covered by a listed pointer when it equals it or sits under it.</summary>
    private static bool Covers(IReadOnlyList<string> listed, string path) =>
        listed.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

    private bool IsUntrusted(HookCallContext context, string path, JsonElement value, bool hardTainted)
    {
        var known = false;
        foreach (var resolver in _resolvers)
        {
            if (resolver.Resolve(context.SessionId, path, value) is { } label)
            {
                if (label.Integrity == Integrity.Untrusted)
                {
                    return true;
                }

                known = true;
            }
        }

        // Unknown to every resolver: untrusted only when the session has read untrusted input (doc 15).
        return !known && hardTainted;
    }

    private static IEnumerable<(string Path, JsonElement Value)> Leaves(JsonElement root)
    {
        var count = 0;
        var stack = new Stack<(string Path, JsonElement Value, int Depth)>();
        stack.Push((string.Empty, root, 0));
        while (stack.Count > 0 && count < _maxLeaves)
        {
            var (path, value, depth) = stack.Pop();
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when depth < _maxDepth:
                    foreach (var prop in value.EnumerateObject())
                    {
                        stack.Push((path + "/" + prop.Name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal), prop.Value, depth + 1));
                    }

                    break;
                case JsonValueKind.Array when depth < _maxDepth:
                    var i = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        stack.Push((path + "/" + i++, item, depth + 1));
                    }

                    break;
                case JsonValueKind.Object:
                case JsonValueKind.Array:
                    // Too deep to inspect: the whole subtree counts as one leaf, so it cannot hide a value.
                    count++;
                    yield return (path, value);
                    break;
                case JsonValueKind.Null:
                    break;
                default:
                    count++;
                    yield return (path, value);
                    break;
            }
        }
    }
}
