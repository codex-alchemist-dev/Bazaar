using System.Text.Json;

namespace Bazaar.Server.ToolHooks;

/// <summary>
/// The test a <see cref="HookVerdict.Modify"/> must pass (doc 80 section 6.4a rule 4): the new value may only be a narrowing of the old one.
/// An object may lose properties and each kept property must itself narrow; a string may become a prefix of itself; an array may become a
/// subsequence whose kept items are unchanged; a number may move toward zero without changing sign; booleans and null must stay. Anything
/// that adds a property, a value or a longer text is not a narrowing. The caller still re-runs the policy engine on the result.
/// </summary>
public static class ArgumentNarrowing
{
    /// <summary>True when <paramref name="modified"/> only narrows <paramref name="original"/>.</summary>
    public static bool IsNarrowing(JsonElement original, JsonElement modified) => Narrows(original, modified, 0);

    /// <summary>True when the result text only got shorter. Redaction and truncation never lengthen a result.</summary>
    public static bool IsNoLongerThan(string original, JsonElement redacted) =>
        redacted.GetRawText().Length <= original.Length;

    private static bool Narrows(JsonElement o, JsonElement m, int depth)
    {
        if (depth > 32)
        {
            return false;
        }

        switch (o.ValueKind)
        {
            case JsonValueKind.Object:
                if (m.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                foreach (var prop in m.EnumerateObject())
                {
                    if (!o.TryGetProperty(prop.Name, out var before) || !Narrows(before, prop.Value, depth + 1))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Array:
                if (m.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                var source = o.EnumerateArray().ToArray();
                var next = 0;
                foreach (var item in m.EnumerateArray())
                {
                    while (next < source.Length && !Equal(source[next], item))
                    {
                        next++;
                    }

                    if (next == source.Length)
                    {
                        return false;
                    }

                    next++;
                }

                return true;
            case JsonValueKind.String:
                return m.ValueKind == JsonValueKind.String
                       && (o.GetString() ?? string.Empty).StartsWith(m.GetString() ?? string.Empty, StringComparison.Ordinal);
            case JsonValueKind.Number:
                if (m.ValueKind != JsonValueKind.Number || !o.TryGetDecimal(out var ov) || !m.TryGetDecimal(out var mv))
                {
                    return false;
                }

                return ov >= 0 ? mv >= 0 && mv <= ov : mv <= 0 && mv >= ov;
            default:
                return o.ValueKind == m.ValueKind;
        }
    }

    private static bool Equal(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.GetRawText() == b.GetRawText();
}
