using System.Text.RegularExpressions;

namespace Bazaar.Server.Constellation.Memory.Write;

/// <summary>
/// Which Vault paths an agent's memory batch may write (docs/design/08-memory-system.md section 2 and 6.3): the agent's own
/// <c>agents/&lt;agent&gt;/memory/</c> area, a project area <c>projects/&lt;slug&gt;/memory/</c> (the tool checks membership), and, for a company proposal, <c>company/candidates/&lt;ulid&gt;.md</c>. Nothing else is committed by the batch.
/// The tool layer and the batch writer both ask here, so a write the batch would refuse is never queued.
/// </summary>
public static partial class MemoryWritePaths
{
    /// <summary>The staging area for company proposals; never retrievable (doc 08 6.3 step 6).</summary>
    public const string CompanyCandidatePrefix = "company/candidates/";

    /// <summary>Returns null when the path may be committed for the agent, otherwise the reason it may not.</summary>
    public static string? Refusal(string agentId, string path)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(path);
        var own = $"agents/{agentId}/memory/";
        if (path.StartsWith(own, StringComparison.Ordinal))
        {
            return null;
        }

        if (Notes.MemoryAreas.IsCompanyCandidatePath(path) || ProjectArea().IsMatch(path))
        {
            return null;
        }

        return $"A write is outside {own}, a project memory area and the company candidates.";
    }

    [GeneratedRegex("^projects/[^/]+/memory/[^/].*\\.md$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectArea();
}
