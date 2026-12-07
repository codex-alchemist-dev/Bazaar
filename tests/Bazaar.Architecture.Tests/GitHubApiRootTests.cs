namespace Bazaar.Architecture.Tests;

/// <summary>
/// The crash issue filer reads its GitHub API root from configuration (<c>Bazaar:GitHub:ApiBaseAddress</c>), so GitHub Enterprise works. The
/// only <c>api.github.com</c> literal allowed in its project is the documented default in <c>DiagnosticsModule.cs</c>.
/// </summary>
public sealed class GitHubApiRootTests
{
    [Fact]
    public void The_crash_filer_hard_codes_no_github_api_host_outside_its_default()
    {
        var sources = ArchitectureRules.SourceFiles([Path.Combine(RepoPaths.Root, "src", "Bazaar.Server.Diagnostics.Adapters")]);
        var offenders = sources
            .Where(s => s.Text.Contains("api.github.com", StringComparison.Ordinal) && Path.GetFileName(s.Path) != "DiagnosticsModule.cs")
            .Select(s => s.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Read the GitHub API root from configuration (DiagnosticsModule.GitHubApiBaseAddress) instead of a literal. Offending files:\n"
            + string.Join('\n', offenders));
    }
}
