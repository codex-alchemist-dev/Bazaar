using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bazaar.CodingBench.Cli;

/// <summary>
/// Recovers tool calls a model wrote as text instead of in <c>tool_calls</c> (small local models often do): a fenced code block or a
/// <c>&lt;tool_call&gt;</c> element holding <c>{"name": ..., "arguments": {...}}</c>. Only names in <paramref name="knownTools"/> count.
/// </summary>
internal static partial class TextToolCalls
{
    public static IReadOnlyList<BenchToolCall> Parse(string? text, IReadOnlySet<string> knownTools)
    {
        var calls = new List<BenchToolCall>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return calls;
        }

        foreach (Match m in Blocks().Matches(text))
        {
            var body = m.Groups["fence"].Success ? m.Groups["fence"].Value : m.Groups["tag"].Value;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(body.Trim());
            }
            catch (JsonException)
            {
                continue;
            }

            foreach (var item in node is JsonArray array ? array : [node])
            {
                var name = (item?["name"] ?? item?["tool"])?.GetValue<string>();
                if (name is null || !knownTools.Contains(name))
                {
                    continue;
                }

                var args = item!["arguments"] ?? item["parameters"] ?? item["args"];
                var json = args is JsonValue v && v.TryGetValue<string>(out var s) ? s : args?.ToJsonString() ?? "{}";
                calls.Add(new BenchToolCall("text-" + (calls.Count + 1), name, json));
            }
        }

        return calls;
    }

    [GeneratedRegex(@"```(?:json|tool_call|tool)?\s*\n(?<fence>.*?)```|<tool_call>(?<tag>.*?)</tool_call>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Blocks();
}
