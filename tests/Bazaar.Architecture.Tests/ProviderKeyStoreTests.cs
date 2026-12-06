using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Guard for doc 14 (DECIDED C05): provider keys come from the secret store, so a provider, gateway, mail, forge, engine or embeddings
/// adapter never reads a key from the process environment. Only the KEK reference and the database credential are bootstrap values,
/// and those are resolved by the bootstrap resolver in Bazaar.Secrets, not by an adapter. The allow-list names the few non-key reads
/// (the PATH lookup and the pass-through of non-credential variables to a child process); a new entry needs a reason here.
/// </summary>
public sealed class ProviderKeyStoreTests
{
    // Adapter projects: every provider, gateway, mail, forge, engine and embeddings project under src.
    private static readonly Regex _adapterProject = new(
        @"^Bazaar\.Server\.(Providers(\..+)?|Gateway(\..+)?|Mail(\..+)?|GitHub|Forges?(\..+)?|Engines?(\..+)?|Embeddings(\..+)?)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex _envRead = new(@"\bEnvironment\.GetEnvironmentVariables?\b", RegexOptions.CultureInvariant);

    /// <summary>Repo-relative files that read the environment for a reason other than a key, with that reason.</summary>
    internal static readonly Dictionary<string, string> NonKeyEnvironmentReads = new(StringComparer.Ordinal)
    {
        ["src/Bazaar.Server.Providers.ClaudeCode/ClaudeCodeAdapter.cs"] = "PATH lookup, and the pass-through of non-credential variables; ANTHROPIC_ and CLAUDE_ names are skipped",
        ["src/Bazaar.Server.Providers.ClaudeCode/ClaudeCodeHealth.cs"] = "reports whether a stray ANTHROPIC_ or CLAUDE_ variable is set; it never reads the value into a request",
        ["src/Bazaar.Server.Providers.ClaudeCode/GuidedSetup.cs"] = "PATH lookup for the claude binary",
        ["src/Bazaar.Server.Providers.Linux/SystemdCredsSecretResolver.cs"] = "CREDENTIALS_DIRECTORY, the systemd-creds bootstrap channel for the KEK and database credential",
        ["src/Bazaar.Server.Engines/Processes/ChildProcessEnvironment.cs"] = "builds the scrubbed environment of an engine child process",
    };

    private static IEnumerable<string> AdapterDirectories() =>
        Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
            .Where(d => _adapterProject.IsMatch(Path.GetFileName(d)));

    /// <summary>Repo-relative paths of adapter files that read the environment.</summary>
    internal static IEnumerable<string> EnvironmentReaders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => _envRead.IsMatch(s.Text))
            .Select(s => s.Path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    [Fact]
    public void NoAdapterReadsAKeyFromTheEnvironment()
    {
        var offenders = EnvironmentReaders(ArchitectureRules.SourceFiles(AdapterDirectories()))
            .Where(p => !NonKeyEnvironmentReads.ContainsKey(p))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Adapters must take keys from the secret store (secret://bazaar/providers/...), not the environment (doc 14, C05). Offending files:\n"
            + string.Join('\n', offenders));
    }

    [Fact]
    public void TheAllowListHasNoStaleEntries()
    {
        var readers = EnvironmentReaders(ArchitectureRules.SourceFiles(AdapterDirectories())).ToHashSet(StringComparer.Ordinal);
        var stale = NonKeyEnvironmentReads.Keys.Where(k => !readers.Contains(k)).ToList();

        Assert.True(stale.Count == 0, "These allow-list entries no longer read the environment; remove them:\n" + string.Join('\n', stale));
    }

    [Fact]
    public void TheGuardFlagsAnAdapterThatReadsAKeyFromTheEnvironment()
    {
        var offenders = EnvironmentReaders(
        [
            ("src/Bazaar.Server.Providers.Gemini/Seeded.cs", "var key = Environment.GetEnvironmentVariable(\"GEMINI_KEY\");"),
            ("src/Bazaar.Server.Providers.Gemini/Clean.cs", "var key = await store.ReadAsync();"),
        ]).ToList();

        Assert.Equal(["src/Bazaar.Server.Providers.Gemini/Seeded.cs"], offenders);
    }

    [Theory]
    [InlineData("Bazaar.Server.Providers.Anthropic", true)]
    [InlineData("Bazaar.Server.Gateway", true)]
    [InlineData("Bazaar.Server.Mail.Generic", true)]
    [InlineData("Bazaar.Server.Embeddings.Remote", true)]
    [InlineData("Bazaar.Server.Secrets.Postgres", false)]
    [InlineData("Bazaar.Server.Identity.Kek.OpenBao", false)]
    public void TheAdapterPatternCoversProvidersAndNotTheBootstrapOnes(string project, bool expected) =>
        Assert.Equal(expected, _adapterProject.IsMatch(project));
}
