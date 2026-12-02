namespace Bazaar.Server.Vault.Markdown;

/// <summary>
/// The typed YAML front matter of a Vault document (doc 18, "Front matter").
/// <see cref="Type"/> is one of the document types in <see cref="KnownTypes"/>.
/// </summary>
public sealed record VaultFrontMatter(
    string Id,
    string Type,
    string Title,
    string? Project,
    string? Status,
    IReadOnlyList<string> Aliases,
    string? Owner,
    string? SourceTrust,
    string? Tier)
{
    /// <summary>The per-kind memory types of doc 08 section 1. The index stores each of them as <c>memory</c>.</summary>
    public static IReadOnlySet<string> MemoryKindTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "memory-episode", "memory-semantic", "memory-procedure", "memory-failure", "memory-preference", "memory-working", "memory-hive",
    };

    /// <summary>The document types allowed by doc 18.</summary>
    public static IReadOnlySet<string> KnownTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "index", "plan", "deep-dive", "research", "constitution", "decision", "archive",
        "memory", "summary", "twin", "charter", "draft",
    };
}
