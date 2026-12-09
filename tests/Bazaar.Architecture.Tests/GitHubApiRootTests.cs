namespace Bazaar.Architecture.Tests;

/// <summary>
/// Where GitHub lives is an operator setting (<c>Bazaar:GitHub:ApiBaseAddress</c> and <c>Bazaar:GitHub:WebBaseAddress</c>, owned by
/// the Identity module, doc 21 and doc 43). No source file may hold a <c>https://api.github.com</c> string literal or a <c>https://github.com</c> base
/// literal, bare or followed by an interpolated path, except the shared defaults and the option defaults listed here, each with its reason.
/// </summary>
public sealed class GitHubApiRootTests
{
    /// <summary>File name (under src) to the reason it may hold a literal. A file here is an option default, not a hard-coded call.</summary>
    private static readonly Dictionary<string, string> _allowed = new(StringComparer.Ordinal)
    {
        ["GitHubEndpointSettings.cs"] = "the shared defaults",
        ["GitHubProviderUiOptions.cs"] = "client option default; a client has no server configuration, so its head passes the web address the server reports",
    };

    [Fact]
    public void No_source_hard_codes_a_github_host_outside_the_shared_defaults()
    {
        var sources = ArchitectureRules.SourceFiles([Path.Combine(RepoPaths.Root, "src")]);
        var offenders = sources
            .Where(s => (s.Text.Contains("\"https://api.github.com", StringComparison.Ordinal)
                    || s.Text.Contains("\"https://github.com\"", StringComparison.Ordinal)
                    || s.Text.Contains("\"https://github.com/\"", StringComparison.Ordinal)
                    || s.Text.Contains("\"https://github.com/{", StringComparison.Ordinal))
                && !_allowed.ContainsKey(Path.GetFileName(s.Path)))
            .Select(s => s.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Read the GitHub address from GitHubEndpointSettings instead of a literal. Offending files:\n" + string.Join('\n', offenders));
    }
}
