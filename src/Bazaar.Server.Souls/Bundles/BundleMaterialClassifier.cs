using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Souls.Bundles;

/// <summary>
/// Classifies a candidate bundle file from its path and its content, never from the caller's declared category
/// (docs/design/07-soul-system.md, "Soul Marketplace: memory exclusion", rule 3: the check runs on the bundle contents, not on the
/// caller's intent). Memory and reputation material, the Passport, session cookies, VM disks, raw embeddings, the Mirror Agent
/// profile, GC messages and Kanban items are never exportable, whatever category a caller gave the file.
/// </summary>
public static class BundleMaterialClassifier
{
    private const int _maxScanBytes = 1024 * 1024;

    private static readonly string[] _vmDiskExtensions = [".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".qcow", ".img", ".iso"];

    private static readonly string[] _embeddingExtensions = [".npy", ".npz", ".faiss", ".hnsw"];

    /// <summary>Front-matter or JSON keys that mark a memory note, a lesson or a memory index row.</summary>
    private static readonly HashSet<string> _memoryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "memory", "memories", "memory_kind", "memory_tier", "memory-kind", "memory-tier", "lessons", "lesson", "memory_index",
    };

    /// <summary>Front-matter or JSON keys that mark reputation history, scores or peer-review evidence.</summary>
    private static readonly HashSet<string> _reputationKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "reputation", "reputation_score", "reputation_history", "reputation-score", "reputation-history", "peer_review", "peer_reviews",
    };

    /// <summary>Values of a <c>kind</c>, <c>type</c> or <c>category</c> field that mark memory material.</summary>
    private static readonly HashSet<string> _memoryValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "memory", "memory-note", "memory_note", "lesson", "lessons", "private-memory",
    };

    private static readonly string[] _kindKeys = ["kind", "type", "category"];

    /// <summary>
    /// Returns the exclusion categories (see <see cref="BundleCategories"/>) the file belongs to, with the reason for each, or an
    /// empty list when nothing marks it as excluded material. Path signals are always checked; content signals are checked for
    /// text files up to one MiB.
    /// </summary>
    public static IReadOnlyList<MaterialFinding> Classify(string path, ReadOnlySpan<byte> content)
    {
        ArgumentNullException.ThrowIfNull(path);
        var findings = new List<MaterialFinding>();
        ClassifyPath(path, findings);
        ClassifyContent(content, findings);
        return findings;
    }

    private static void ClassifyPath(string path, List<MaterialFinding> findings)
    {
        var segments = path.Split('/');
        var fileName = segments[^1];
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        foreach (var segment in segments)
        {
            var name = segment.Contains('.', StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(segment) : segment;
            Add(findings, BundleCategories.PrivateMemory, $"path segment '{segment}'", name, "memory", "memories", "lessons", "lesson", "memory-index", "memory_index");
            Add(findings, BundleCategories.Reputation, $"path segment '{segment}'", name, "reputation", "reputations");
            Add(findings, BundleCategories.PassportEntries, $"path segment '{segment}'", name, "passport", "passports");
            Add(findings, BundleCategories.SessionCookies, $"path segment '{segment}'", name, "cookies", "cookie-profile", "session-cookies");
            Add(findings, BundleCategories.RawEmbeddings, $"path segment '{segment}'", name, "embeddings", "raw-embeddings");
            Add(findings, BundleCategories.MirrorAgentProfile, $"path segment '{segment}'", name, "mirror-agent", "mirror-agent-profile", "mirror_agent");
            Add(findings, BundleCategories.GcMessages, $"path segment '{segment}'", name, "gc-messages", "gc_messages");
            Add(findings, BundleCategories.Kanban, $"path segment '{segment}'", name, "kanban");
        }

        if (_vmDiskExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            findings.Add(new MaterialFinding(BundleCategories.VmDisks, $"file extension '{extension}'"));
        if (_embeddingExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            findings.Add(new MaterialFinding(BundleCategories.RawEmbeddings, $"file extension '{extension}'"));
        if (stem.StartsWith("memory-", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("memory_", StringComparison.OrdinalIgnoreCase))
            findings.Add(new MaterialFinding(BundleCategories.PrivateMemory, $"file name '{fileName}'"));
    }

    private static void Add(List<MaterialFinding> findings, string category, string reason, string name, params string[] names)
    {
        if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
            findings.Add(new MaterialFinding(category, reason));
    }

    private static void ClassifyContent(ReadOnlySpan<byte> content, List<MaterialFinding> findings)
    {
        if (content.Length == 0 || content.Length > _maxScanBytes || content.IndexOf((byte)0) >= 0)
            return;

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return;
        }

        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            ClassifyJson(trimmed, findings);
        else if (trimmed.StartsWith("---", StringComparison.Ordinal))
            ClassifyFrontMatter(trimmed, findings);
    }

    private static void ClassifyFrontMatter(string text, List<MaterialFinding> findings)
    {
        var lines = text.Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.StartsWith("---", StringComparison.Ordinal))
                return;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || char.IsWhiteSpace(line[0]))
                continue;

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim().Trim('"', '\'');
            CheckField(key, value, "front matter", findings);
        }
    }

    private static void ClassifyJson(string text, List<MaterialFinding> findings)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                ClassifyObject(root, findings);
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray().Take(64))
                {
                    if (item.ValueKind == JsonValueKind.Object)
                        ClassifyObject(item, findings);
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON after all; the path signals already ran.
        }
    }

    private static void ClassifyObject(JsonElement obj, List<MaterialFinding> findings)
    {
        foreach (var property in obj.EnumerateObject())
        {
            var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? string.Empty : string.Empty;
            CheckField(property.Name, value, "JSON field", findings);
        }
    }

    private static void CheckField(string key, string value, string where, List<MaterialFinding> findings)
    {
        if (_memoryKeys.Contains(key))
            findings.Add(new MaterialFinding(BundleCategories.PrivateMemory, $"{where} key '{key}'"));
        if (_reputationKeys.Contains(key))
            findings.Add(new MaterialFinding(BundleCategories.Reputation, $"{where} key '{key}'"));
        if (_kindKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
        {
            if (_memoryValues.Contains(value))
                findings.Add(new MaterialFinding(BundleCategories.PrivateMemory, $"{where} '{key}: {value}'"));
            else if (string.Equals(value, "reputation", StringComparison.OrdinalIgnoreCase))
                findings.Add(new MaterialFinding(BundleCategories.Reputation, $"{where} '{key}: {value}'"));
        }
    }
}

/// <summary>One reason a file is excluded material: the exclusion category and what in the path or content showed it.</summary>
/// <param name="Category">A category from <see cref="BundleCategories"/>.</param>
/// <param name="Reason">What showed it, such as a path segment or a front-matter key. Never the content itself.</param>
public sealed record MaterialFinding(string Category, string Reason);

/// <summary>
/// An export was refused because it contained material the Soul export never carries (memory, reputation, Passport and the rest),
/// or a file outside the exportable set. The exporter fails loudly instead of leaving the file out
/// (docs/design/07-soul-system.md, "Soul Marketplace: memory exclusion"). The caller removes the files and exports again.
/// </summary>
public sealed class BundleExcludedMaterialException : Exception
{
    /// <summary>Creates the exception. <paramref name="violations"/> must not be empty.</summary>
    public BundleExcludedMaterialException(IReadOnlyList<ExcludedFileViolation> violations)
        : base(Describe(violations))
    {
        ArgumentNullException.ThrowIfNull(violations);
        Violations = violations;
    }

    /// <summary>Every refused file, in input order.</summary>
    public IReadOnlyList<ExcludedFileViolation> Violations { get; }

    private static string Describe(IReadOnlyList<ExcludedFileViolation> violations)
    {
        ArgumentNullException.ThrowIfNull(violations);
        if (violations.Count == 0)
            throw new ArgumentException("At least one violation is required.", nameof(violations));
        return "The Soul export refused excluded material: "
            + string.Join("; ", violations.Select(v => $"{v.Path} ({v.Category}: {v.Reason})"));
    }
}

/// <summary>One refused file.</summary>
/// <param name="Path">The bundle-relative path the caller gave.</param>
/// <param name="Category">The exclusion category that applies.</param>
/// <param name="Reason">Why, without quoting content.</param>
public sealed record ExcludedFileViolation(string Path, string Category, string Reason);
