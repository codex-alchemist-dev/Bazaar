using System.Text;

namespace Bazaar.Server.Twin;

/// <summary>
/// Reads the generated Twin pages from the Vault checkout (<c>twin/&lt;project&gt;/&lt;page&gt;.md</c>, written by <see cref="TwinPageWriter"/>).
/// A page is the output of <see cref="TwinPageRenderer"/>: a paragraph per sentence, each ending in <c>&lt;!-- source: REF --&gt;</c>.
/// A paragraph with no source comment is returned with a null source, and the pane shows it as "missing source".
/// </summary>
public sealed class VaultTwinPageReader(string repoPath) : ITwinPageReader
{
    private const string _marker = "<!-- source:";

    private readonly string _repoPath = repoPath ?? throw new ArgumentNullException(nameof(repoPath));

    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinPageView>> ReadPagesAsync(string projectId, CancellationToken ct)
    {
        TwinPaths.ValidateSegment(projectId, nameof(projectId));
        var folder = Path.Combine(_repoPath, TwinPaths.Folder, projectId);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var pages = new List<TwinPageView>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.md").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!IsSegment(name))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(file, Encoding.UTF8, ct).ConfigureAwait(false);
            pages.Add(new TwinPageView(name, ParseSentences(text)));
        }

        return pages;
    }

    /// <summary>The sentences of a rendered page: the paragraphs after the front matter and the title heading.</summary>
    public static IReadOnlyList<TwinSentenceView> ParseSentences(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var index = 0;
        if (lines.Length > 0 && lines[0] == "---")
        {
            index = 1;
            while (index < lines.Length && lines[index] != "---")
            {
                index++;
            }

            index++;
        }

        var sentences = new List<TwinSentenceView>();
        for (; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var cut = line.LastIndexOf(_marker, StringComparison.Ordinal);
            if (cut < 0 || !line.EndsWith("-->", StringComparison.Ordinal))
            {
                sentences.Add(new TwinSentenceView(line, null));
                continue;
            }

            var source = line[(cut + _marker.Length)..^3].Trim();
            sentences.Add(new TwinSentenceView(line[..cut].TrimEnd(), source.Length == 0 ? null : source));
        }

        return sentences;
    }

    private static bool IsSegment(string name)
    {
        try
        {
            TwinPaths.ValidateSegment(name, nameof(name));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>A page reader for a host with no Vault checkout: no pages.</summary>
public sealed class NoTwinPageReader : ITwinPageReader
{
    /// <inheritdoc />
    public Task<IReadOnlyList<TwinPageView>> ReadPagesAsync(string projectId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TwinPageView>>([]);
}
