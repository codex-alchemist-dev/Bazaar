using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// Settings of the reviewer (doc 17, "Reviewer session and result sink" [PROPOSED]), under <c>Coding:Review:Reviewer</c>:
/// <c>AgentId</c> (the agent the review runs and posts as; default none), <c>Role</c> (default "Reviewer": the first active agent with this role
/// is used when no id is set), <c>MaxOutputTokens</c> (1500) and <c>MaxReplyChars</c> (8000). Families come from <c>Coding:Review:Families:&lt;modelId&gt;</c>;
/// a model without an entry has the family of the text before its first '/' or '-'.
/// </summary>
public sealed record ReviewerOptions(Guid? AgentId, string Role, int MaxOutputTokens, int MaxReplyChars, IReadOnlyDictionary<string, string> Families)
{
    /// <summary>The reputation tag a recorded review carries (<c>Tag</c>, default "general"; doc 11 tags by touched path are not built yet).</summary>
    public string Tag { get; init; } = "general";

    /// <summary>The configuration section.</summary>
    public const string Section = "Coding:Review:Reviewer";

    /// <summary>Reads the options; a bad value stops the host start with the key named.</summary>
    public static ReviewerOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Guid? id = null;
        var text = configuration[$"{Section}:AgentId"];
        if (!string.IsNullOrWhiteSpace(text))
        {
            id = Guid.TryParse(text, out var g) ? g : throw new InvalidOperationException($"{Section}:AgentId must be a GUID.");
        }

        var families = configuration.GetSection("Coding:Review:Families").GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .ToDictionary(c => c.Key, c => c.Value!.Trim(), StringComparer.Ordinal);
        var role = configuration[$"{Section}:Role"];
        return new ReviewerOptions(
            id,
            string.IsNullOrWhiteSpace(role) ? "Reviewer" : role.Trim(),
            Read(configuration, "MaxOutputTokens", 1500),
            Read(configuration, "MaxReplyChars", 8000),
            families)
        {
            Tag = string.IsNullOrWhiteSpace(configuration[$"{Section}:Tag"]) ? "general" : configuration[$"{Section}:Tag"]!.Trim(),
        };
    }

    /// <summary>The family of a model: the configured one, else the text before its first '/' or '-', else the id.</summary>
    public string FamilyOf(string modelId)
    {
        if (Families.TryGetValue(modelId, out var family))
        {
            return family;
        }

        var cut = modelId.IndexOfAny(['/', '-']);
        return cut > 0 ? modelId[..cut] : modelId;
    }

    private static int Read(IConfiguration configuration, string name, int fallback)
    {
        var text = configuration[$"{Section}:{name}"];
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : throw new InvalidOperationException($"{Section}:{name} must be a positive whole number.");
    }
}
