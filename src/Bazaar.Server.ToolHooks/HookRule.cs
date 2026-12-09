using System.Text.Json;

namespace Bazaar.Server.ToolHooks;

/// <summary>What a rule does when it matches.</summary>
public enum HookRuleEffect
{
    /// <summary>Refuse the call.</summary>
    Deny,

    /// <summary>Hold the call for approval.</summary>
    Ask,

    /// <summary>List an exception in <c>ask-all</c> mode. Never grants anything the policy engine refuses.</summary>
    Allow,
}

/// <summary>
/// One policy rule as data (doc 80 section 6.4a): <c>{ "effect", "tool", "args": { "&lt;json-pointer&gt;": "&lt;glob&gt;" }, "labels": [...] }</c>.
/// Every present field must match. Globs only.
/// </summary>
/// <param name="Effect">What the rule does.</param>
/// <param name="Tool">Glob over tool names.</param>
/// <param name="Args">JSON pointer to glob. A pointer that is not in the arguments makes the rule not apply.</param>
/// <param name="Labels">The rule applies when the call carries at least one of these labels. Empty means no label condition.</param>
public sealed record HookRule(HookRuleEffect Effect, string Tool, IReadOnlyDictionary<string, string> Args, IReadOnlyList<string> Labels)
{
    /// <summary>Most rules one list may hold.</summary>
    public const int MaxRules = 256;

    /// <summary>Parses a rule list. Throws <see cref="FormatException"/> naming the problem; a bad list is never half-applied.</summary>
    public static IReadOnlyList<HookRule> ParseList(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException ex)
        {
            throw new FormatException("Hook rules are not valid JSON: " + ex.Message);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("Hook rules must be a JSON array.");
            }

            if (doc.RootElement.GetArrayLength() > MaxRules)
            {
                throw new FormatException($"Hook rules may hold at most {MaxRules} entries.");
            }

            var rules = new List<HookRule>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                rules.Add(ParseOne(item));
            }

            return rules;
        }
    }

    private static HookRule ParseOne(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Each hook rule must be an object.");
        }

        HookRuleEffect? effect = null;
        string? tool = null;
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        var labels = new List<string>();
        foreach (var prop in item.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "effect":
                    effect = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() switch
                    {
                        "deny" => HookRuleEffect.Deny,
                        "ask" => HookRuleEffect.Ask,
                        "allow" => HookRuleEffect.Allow,
                        _ => null,
                    } : null;
                    if (effect is null)
                    {
                        throw new FormatException("A rule's effect must be \"deny\", \"ask\" or \"allow\".");
                    }

                    break;
                case "tool":
                    tool = RequireGlob(prop.Value, "tool");
                    break;
                case "args":
                    if (prop.Value.ValueKind != JsonValueKind.Object)
                    {
                        throw new FormatException("A rule's args must be an object of JSON pointer to glob.");
                    }

                    foreach (var arg in prop.Value.EnumerateObject())
                    {
                        if (arg.Name.Length > 0 && arg.Name[0] != '/')
                        {
                            throw new FormatException($"'{arg.Name}' is not a JSON pointer.");
                        }

                        args[arg.Name] = RequireGlob(arg.Value, "args");
                    }

                    break;
                case "labels":
                    if (prop.Value.ValueKind != JsonValueKind.Array)
                    {
                        throw new FormatException("A rule's labels must be an array of strings.");
                    }

                    foreach (var label in prop.Value.EnumerateArray())
                    {
                        if (label.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(label.GetString()))
                        {
                            throw new FormatException("A rule's labels must be non-blank strings.");
                        }

                        labels.Add(label.GetString()!);
                    }

                    break;
                default:
                    throw new FormatException($"Unknown rule field '{prop.Name}'.");
            }
        }

        if (effect is null || tool is null)
        {
            throw new FormatException("A rule needs an effect and a tool glob.");
        }

        return new HookRule(effect.Value, tool, args, labels);
    }

    private static string RequireGlob(JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } glob)
        {
            throw new FormatException($"A rule's {field} glob must be a non-empty string.");
        }

        if (glob.Length > GlobMatcher.MaxPatternLength)
        {
            throw new FormatException($"A rule's {field} glob may hold at most {GlobMatcher.MaxPatternLength} characters.");
        }

        return glob;
    }
}
