using Bazaar.Server.RepoMap;

namespace Bazaar.Server.RepoMap.Tests;

/// <summary>
/// A line-based stand-in for a language extractor, so the builder tests do not depend on any real parser. A line is a declaration when
/// it is not a comment and has a parenthesis or starts with a declaration keyword. The signature is the trimmed line up to its body.
/// </summary>
internal sealed class LineSymbolExtractor : ISymbolExtractor
{
    private static readonly string[] _keywords = ["class ", "struct ", "interface ", "public "];

    /// <inheritdoc />
    public bool Supports(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public Task<IReadOnlyList<CodeSymbol>> ExtractAsync(string path, string content, CancellationToken ct)
    {
        var symbols = new List<CodeSymbol>();
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (!text.Contains('(') && !_keywords.Any(keyword => text.StartsWith(keyword, StringComparison.Ordinal)))
            {
                continue;
            }

            var body = text.IndexOf(" {", StringComparison.Ordinal);
            var signature = (body >= 0 ? text[..body] : text).TrimEnd(';').TrimEnd();
            symbols.Add(new CodeSymbol(SymbolKind.Method, signature, i + 1, signature));
        }

        return Task.FromResult<IReadOnlyList<CodeSymbol>>(symbols);
    }
}
