using System.Globalization;
using System.Text.Json;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ToolHooks;

/// <summary>
/// Evaluates a rule list against one call (doc 80 section 6.4a). Deny rules first, then ask, then allow; the first match in a class wins.
/// Pure and linear in the rule count.
/// </summary>
public static class RuleEvaluator
{
    /// <summary>The label every call in a hard-tainted session carries, so a rule can say "when the session has seen untrusted input".</summary>
    public const string UntrustedLabel = "untrusted";

    /// <summary>The first matching rule's effect, or null when no rule matches.</summary>
    public static (HookRuleEffect Effect, int Index)? Match(IReadOnlyList<HookRule> rules, HookCallContext context)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        if (rules.Count == 0)
        {
            return null;
        }

        HashSet<string>? labels = null;
        foreach (var effect in new[] { HookRuleEffect.Deny, HookRuleEffect.Ask, HookRuleEffect.Allow })
        {
            for (var i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (rule.Effect != effect)
                {
                    continue;
                }

                if (Applies(rule, context, ref labels))
                {
                    return (effect, i);
                }
            }
        }

        return null;
    }

    private static bool Applies(HookRule rule, HookCallContext context, ref HashSet<string>? labels)
    {
        if (!GlobMatcher.IsMatch(rule.Tool, context.Tool))
        {
            return false;
        }

        // A value too long to judge matches a deny or ask rule (so padding cannot dodge it) and never an allow rule.
        var failClosedOnLong = rule.Effect != HookRuleEffect.Allow;
        foreach (var (pointer, glob) in rule.Args)
        {
            if (!TryResolve(context.Arguments, pointer, out var value))
            {
                return false;
            }

            var text = Render(value);
            if (text.Length > GlobMatcher.MaxValueLength)
            {
                if (!failClosedOnLong)
                {
                    return false;
                }

                continue;
            }

            if (!GlobMatcher.IsMatch(glob, text))
            {
                return false;
            }
        }

        if (rule.Labels.Count > 0)
        {
            labels ??= CollectLabels(context);
            if (!rule.Labels.Any(labels.Contains))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<string> CollectLabels(HookCallContext context)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var values in context.ArgLabels.Values)
        {
            set.UnionWith(values);
        }

        if (context.Taint.State == TaintState.Hard)
        {
            set.Add(UntrustedLabel);
        }

        return set;
    }

    private static string Render(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => value.GetRawText(),
    };

    /// <summary>Resolves an RFC 6901 pointer. The empty pointer is the whole value.</summary>
    internal static bool TryResolve(JsonElement root, string pointer, out JsonElement value)
    {
        value = root;
        if (pointer.Length == 0)
        {
            return true;
        }

        foreach (var raw in pointer.Split('/').Skip(1))
        {
            var token = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when value.TryGetProperty(token, out var next):
                    value = next;
                    break;
                case JsonValueKind.Array when int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                                              && index < value.GetArrayLength():
                    value = value[index];
                    break;
                default:
                    return false;
            }
        }

        return true;
    }
}
