using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.ExportFramework;

namespace Bazaar.Server.Export.Markdown;

/// <summary>
/// The Markdown export provider <c>md.tree</c> (doc 76 section 5.2, doc 44 section 4.3): a Vault tree as Markdown files under
/// <c>tree/</c>, paths and bytes as stored. The dataset (default <c>vault_files</c>) has rows with exactly two fields, <c>path</c> (a relative
/// <c>.md</c> path) and <c>content</c> (the file text). It supports a round trip: with a token it adds the key <c>bazaar_snapshot</c> to
/// each file's front matter (creating the block when the file has none), the only change it makes to a file (section 6.3). Without a
/// token every file is written byte for byte. An empty dataset writes one empty marker file, <c>tree/.bazaar-empty</c>, so a run always
/// has a file. The transcript variant of section 5.2 is not built: doc 76 gives no layout for it.
/// </summary>
public sealed partial class MarkdownExportProvider : IExportProvider, IExportProviderSelfTest
{
    /// <summary>The provider id.</summary>
    public const string ProviderId = "md.tree";

    /// <summary>The dataset used when the request names none.</summary>
    public const string DefaultDataset = "vault_files";

    /// <summary>The front-matter key that carries the round-trip token.</summary>
    public const string TokenKey = "bazaar_snapshot";

    /// <summary>The folder the files are written under.</summary>
    public const string TreeFolder = "tree/";

    public string Id => ProviderId;

    public string FormatVersion => "1.0.0";

    public bool SupportsRoundTrip => true;

    public ExportScopeKinds SupportedScopes => ExportScopeKinds.All;

    /// <inheritdoc />
    public async IAsyncEnumerable<ExportChunk> GenerateAsync(ExportContext ctx, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var dataset = ctx.Request.Parameters.TryGetValue("dataset", out var name) ? name : DefaultDataset;
        if (!DatasetName().IsMatch(dataset))
        {
            throw new ArgumentException("dataset must be 1 to 64 characters of a-z, 0-9, '_', '.' or '-'.", nameof(ctx));
        }

        var token = ctx.Request.IncludeRoundTripToken ? ctx.RoundTripToken : null;
        if (ctx.Request.IncludeRoundTripToken && string.IsNullOrEmpty(token))
        {
            // Fail closed (doc 76 section 6.3): a round-trip tree without its signed token could be re-imported as "overwrite with ours".
            throw new InvalidOperationException("A round-trip export needs a signed token and none was supplied.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var row in ctx.Data.ReadAsync(dataset, ctx.Request.Scope, ct).ConfigureAwait(false))
        {
            var (path, content) = Fields(row);
            if (!seen.Add(path))
            {
                throw new InvalidDataException("Two rows have the same path.");
            }

            var text = token is null ? content : WithToken(content, token);
            yield return new ExportChunk(TreeFolder + path, "text/markdown", Encoding.UTF8.GetBytes(text));
        }

        if (seen.Count == 0)
        {
            if (token is not null)
            {
                throw new InvalidOperationException("There is no file to carry the token.");
            }

            yield return new ExportChunk(TreeFolder + ".bazaar-empty", "text/plain", ReadOnlyMemory<byte>.Empty);
        }
    }

    /// <summary>
    /// Returns <paramref name="content"/> with the token in its front matter: an existing <c>bazaar_snapshot</c> line is replaced, a
    /// front-matter block without one gains the line before its closing <c>---</c>, and a file with no block gets a new block first.
    /// The file's own line ending style is kept.
    /// </summary>
    public static string WithToken(string content, string token)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrEmpty(token);
        var eol = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var line = $"{TokenKey}: {token}";
        if (!TryFindFrontMatter(content, out var bodyStart, out var closeStart))
        {
            return $"---{eol}{line}{eol}---{eol}{content}";
        }

        var block = content[bodyStart..closeStart];
        var kept = block.Split('\n').Where(l => !l.StartsWith(TokenKey + ":", StringComparison.Ordinal)).ToArray();
        var rebuilt = string.Join('\n', kept);
        if (rebuilt.Length > 0 && !rebuilt.EndsWith('\n'))
        {
            rebuilt += "\n";
        }

        if (eol == "\r\n" && rebuilt.Length > 0 && !rebuilt.EndsWith("\r\n", StringComparison.Ordinal))
        {
            rebuilt = rebuilt.TrimEnd('\n') + "\r\n";
        }

        return content[..bodyStart] + rebuilt + line + eol + content[closeStart..];
    }

    /// <summary>The token in a file's front matter, or null when the file has none (a stripped token, doc 76 section 6.3).</summary>
    public static string? ReadToken(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!TryFindFrontMatter(content, out var bodyStart, out var closeStart))
        {
            return null;
        }

        foreach (var raw in content[bodyStart..closeStart].Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(TokenKey + ":", StringComparison.Ordinal))
            {
                var value = line[(TokenKey.Length + 1)..].Trim();
                return value.Length > 0 ? value : null;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<string?> SelfTestAsync(CancellationToken ct)
    {
        var fixture = new FixtureSource([
            ExportRow.Of(("path", "a/plain.md"), ("content", "# Plain\n")),
            ExportRow.Of(("path", "b.md"), ("content", "---\ntitle: B\n---\nbody [[a/plain]]\n")),
        ]);
        var request = new ExportRequest(ProviderId, Cdax.Core.Principal.System("self-test"), ExportScope.Instance, new Dictionary<string, string>(), true);
        var ctx = new ExportContext("self-test", request, fixture, "v1.fixture.fixture");
        var files = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        await foreach (var chunk in GenerateAsync(ctx, ct).ConfigureAwait(false))
        {
            if (!files.TryGetValue(chunk.Path, out var text))
            {
                files[chunk.Path] = text = new StringBuilder();
            }

            text.Append(Encoding.UTF8.GetString(chunk.Data.Span));
        }

        return files.Count == 2
            && files["tree/a/plain.md"].ToString() == "---\nbazaar_snapshot: v1.fixture.fixture\n---\n# Plain\n"
            && files["tree/b.md"].ToString() == "---\ntitle: B\nbazaar_snapshot: v1.fixture.fixture\n---\nbody [[a/plain]]\n"
            && ReadToken(files["tree/b.md"].ToString()) == "v1.fixture.fixture"
            ? null
            : "the fixture tree does not match its expected text";
    }

    private static bool TryFindFrontMatter(string content, out int bodyStart, out int closeStart)
    {
        bodyStart = closeStart = 0;
        if (!content.StartsWith("---\n", StringComparison.Ordinal) && !content.StartsWith("---\r\n", StringComparison.Ordinal))
        {
            return false;
        }

        bodyStart = content.IndexOf('\n', StringComparison.Ordinal) + 1;
        var position = bodyStart;
        while (position < content.Length)
        {
            var end = content.IndexOf('\n', position);
            var lineEnd = end < 0 ? content.Length : end;
            if (content.AsSpan(position, lineEnd - position).TrimEnd('\r').SequenceEqual("---"))
            {
                closeStart = position;
                return true;
            }

            position = lineEnd + 1;
        }

        return false;
    }

    private static (string Path, string Content) Fields(ExportRow row)
    {
        string? path = null;
        string? content = null;
        foreach (var (key, value) in row.Fields)
        {
            switch (key)
            {
                case "path":
                    path = value;
                    break;
                case "content":
                    content = value;
                    break;
                default:
                    // A field with no place in the tree would be lost silently; the run fails instead.
                    throw new InvalidDataException("A row has a field other than path and content.");
            }
        }

        if (path is null || content is null || !IsSafePath(path))
        {
            throw new InvalidDataException("A row has no safe relative .md path or no content.");
        }

        return (path, content);
    }

    private static bool IsSafePath(string path) =>
        path.Length is > 0 and <= 512
        && path.EndsWith(".md", StringComparison.Ordinal)
        && path.All(c => c >= ' ' && c != '\\' && c != '\u007f')
        && path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..") && !segment.StartsWith(".git", StringComparison.Ordinal));

    [GeneratedRegex("^[a-z0-9_.-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatasetName();

    private sealed class FixtureSource(IReadOnlyList<ExportRow> rows) : IExportDataSource
    {
        public async IAsyncEnumerable<ExportRow> ReadAsync(string dataset, ExportScope scope, [EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var row in rows)
            {
                yield return row;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
