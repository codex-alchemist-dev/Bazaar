using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Souls.Judgments;

/// <summary>
/// Writes judgment decision files into the Vault as <c>decisions/NNNN-slug.md</c> through <see cref="IVaultWriter"/>
/// (docs/design/18-vault.md "Write path" item 8; docs/design/07-soul-system.md "Auditable judgments"). The Vault writer owns the
/// numbering, the front matter (<c>id</c>, <c>type: decision</c>, <c>status</c>) and the commit; this adapter hands it the title
/// and a body that carries the judgment's own record, so no other code writes <c>decisions/</c>.
/// </summary>
/// <remarks>
/// Idempotent by <see cref="DecisionFile.DecisionId"/>: the Vault writer returns the number already written for that document id and
/// commits nothing. When the Vault is not configured the writer is absent and <see cref="WriteAsync"/> throws, so the judgment writer
/// still resolves and a judgment fails loudly instead of being silently dropped.
/// </remarks>
public sealed partial class VaultDecisionFileWriter(IVaultWriter? vault) : IDecisionFileWriter
{
    /// <inheritdoc />
    public async Task<DecisionFileReceipt> WriteAsync(DecisionFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (vault is null)
            throw new InvalidOperationException("The Vault is not configured, so a decision file cannot be written (set Memory:Vault:RepoPath, WriterName and WriterEmail).");

        var (fields, body) = Split(file.Markdown);
        if (!fields.TryGetValue("agent_id", out var agentId) || string.IsNullOrWhiteSpace(agentId))
            throw new ArgumentException("The decision file has no agent_id in its front matter.", nameof(file));
        var title = fields.TryGetValue("title", out var rawTitle) ? Sanitize(rawTitle) : file.Slug;

        var draft = new DecisionDraft(file.DecisionId, file.Slug, title, WithRecord(body, fields), agentId);
        var result = await vault.CreateDecisionAsync(draft, cancellationToken).ConfigureAwait(false);
        var number = result.DecisionNumber
            ?? throw new InvalidOperationException("The Vault writer returned no decision number.");
        return new DecisionFileReceipt($"decisions/{number:D4}-{file.Slug}.md", number);
    }

    /// <summary>The front matter keys and unquoted values, and the Markdown after it.</summary>
    private static (Dictionary<string, string> Fields, string Body) Split(string markdown)
    {
        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return (fields, text);
        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        if (end < 0)
            return (fields, text);
        foreach (var line in text[4..end].Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            fields[line[..colon].Trim()] = Unquote(line[(colon + 1)..].Trim());
        }

        return (fields, text[(end + 5)..].TrimStart('\n'));
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != '"')
            return value;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.GetString() ?? value;
        }
        catch (JsonException)
        {
            return value.Trim('"');
        }
    }

    /// <summary>The Vault forbids <c># | ^ :</c>, <c>%%</c> and wiki-link brackets in a title; those become spaces.</summary>
    private static string Sanitize(string title)
    {
        var cleaned = ForbiddenTitle().Replace(title, " ");
        cleaned = Whitespace().Replace(cleaned, " ").Trim();
        return cleaned.Length == 0 ? "Decision" : cleaned;
    }

    /// <summary>Keeps the judgment's identifiers (the Vault writes only its own front matter) in a closing record section.</summary>
    private static string WithRecord(string body, Dictionary<string, string> fields)
    {
        var builder = new StringBuilder(body.TrimEnd());
        builder.Append("\n\n## Record\n\n");
        foreach (var (key, value) in fields)
        {
            if (key is "title" or "type")
                continue;
            builder.Append("- ").Append(key).Append(": ").Append(value).Append('\n');
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"[#|^:]|%%|\[\[|\]\]")]
    private static partial Regex ForbiddenTitle();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
