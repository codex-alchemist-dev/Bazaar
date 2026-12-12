using System.Text;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Setup.Roadmap;

/// <summary>Renders the two roadmap documents the step writes (doc 38, "Objectives are Vault documents"). Pure.</summary>
internal static class RoadmapDocuments
{
    private static readonly string[] _forbiddenTitleFragments = ["%%", "[[", "]]", "#", "|", "^", ":", "\"", "\\"];

    /// <summary>The title with the characters doc 18 forbids in a title replaced by a space, whitespace collapsed. Empty when nothing is left.</summary>
    public static string SafeTitle(string title)
    {
        var text = title ?? string.Empty;
        foreach (var fragment in _forbiddenTitleFragments)
        {
            text = text.Replace(fragment, " ", StringComparison.Ordinal);
        }

        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A slug of lowercase letters, digits and hyphens (doc 38); <c>objective</c> when the title has none.</summary>
    public static string Slug(string title)
    {
        var builder = new StringBuilder();
        foreach (var c in title.ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > 60)
        {
            slug = slug[..60].Trim('-');
        }

        return slug.Length == 0 ? "objective" : slug;
    }

    public static string Phase(string phaseTitle) =>
        $"---\nid: {VaultUlid.ToUlid(Guid.CreateVersion7())}\ntype: plan\ntitle: \"{phaseTitle}\"\nkind: phase\nstatus: active\n---\n\n# {phaseTitle}\n\nThe first phase of the company's roadmap. Written by setup; edit it freely.\n";

    public static string Objective(string title, string? summary)
    {
        var body = string.IsNullOrWhiteSpace(summary) ? "The company's first objective. Planning rounds break it into cards." : summary.Trim();
        return $"---\nid: {VaultUlid.ToUlid(Guid.CreateVersion7())}\ntype: plan\ntitle: \"{title}\"\nkind: objective\nphase: {RoadmapSetupContract.PhaseSlug}\nstatus: active\ndepends_on: []\n---\n\n# {title}\n\n{body}\n";
    }
}
