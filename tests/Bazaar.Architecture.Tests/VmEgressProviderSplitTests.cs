using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The egress enforcer split (doc 16 WP9; audit P2 item 8). The provider-neutral egress projects hold no Hyper-V or nftables code and
/// reference no provider project. Each provider is its own module project with its own component manifest, and any number of
/// providers may load (DECISIONS-LOG, "Providers are just modules on Core").
/// </summary>
public sealed partial class VmEgressProviderSplitTests
{
    private const string _hyperVProject = "Bazaar.Server.VmEgress.HyperV";
    private const string _nftablesProject = "Bazaar.Server.VmEgress.Nftables";

    /// <summary>The provider-neutral projects: the egress core, its abstractions and the shared enforcer plumbing.</summary>
    private static readonly string[] _neutralProjects =
    [
        "Bazaar.Server.VmEgress",
        "Bazaar.Server.VmEgress.Abstractions",
        "Bazaar.Server.VmEgress.Enforcers",
    ];

    /// <summary>Name suffixes of the provider projects. A neutral project must not reference a project with one of these.</summary>
    private static readonly string[] _providerSuffixes = [".HyperV", ".Nftables"];

    /// <summary>A type declaration whose name contains a provider name.</summary>
    [GeneratedRegex(@"\b(?:class|record|struct|interface|enum)\s+\w*(?:HyperV|Nftables)\w*", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderTypeDeclaration();

    /// <summary>A class that implements <c>ICdaxModule</c>.</summary>
    [GeneratedRegex(@"\bclass\s+\w+\s*:[^{]*\bICdaxModule\b", RegexOptions.CultureInvariant)]
    private static partial Regex CdaxModuleClass();

    /// <summary>A public static <c>ComponentManifest</c> member, the shape every Bazaar component uses.</summary>
    [GeneratedRegex(@"\bpublic\s+static\s+ComponentManifest\s+\w+\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex StaticManifest();

    /// <summary>Declarations in source text whose type name contains a provider name, as "path: declaration".</summary>
    internal static IEnumerable<string> ProviderTypeFindings(IEnumerable<(string Path, string Text)> sources) =>
        from source in sources
        from match in ProviderTypeDeclaration().Matches(source.Text)
        select $"{source.Path}: {match.Value}";

    [Fact]
    public void Neutral_egress_projects_reference_no_provider_project()
    {
        var found = _neutralProjects
            .SelectMany(project => ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).Select(reference => $"{project} -> {reference}"))
            .Where(edge => _providerSuffixes.Any(suffix => edge.EndsWith(suffix, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(found.Length == 0, "The neutral egress projects must not reference a provider project (audit P2 item 8):\n" + string.Join('\n', found));
    }

    [Fact]
    public void Neutral_egress_sources_declare_no_hyperv_or_nftables_type()
    {
        var findings = ProviderTypeFindings(ArchitectureRules.SourceFiles(_neutralProjects.Select(RepoPaths.SourceDirectory))).ToArray();

        Assert.True(findings.Length == 0, "Provider code belongs in its own provider project, not in the neutral egress projects:\n" + string.Join('\n', findings));
    }

    [Fact]
    public void The_egress_core_has_no_rules_folder()
    {
        var rules = Path.Combine(RepoPaths.SourceDirectory("Bazaar.Server.VmEgress"), "Rules");

        Assert.False(Directory.Exists(rules), "The rule generators moved to the provider projects; the egress core keeps no Rules folder.");
    }

    [Theory]
    [InlineData(_hyperVProject)]
    [InlineData(_nftablesProject)]
    public void Each_provider_is_a_project_with_a_module_and_a_static_manifest(string project)
    {
        Assert.True(File.Exists(RepoPaths.ProjectFile(project)), $"The provider project {project} is missing.");

        var modules = ArchitectureRules.SourceFiles([RepoPaths.SourceDirectory(project)])
            .Where(source => CdaxModuleClass().IsMatch(source.Text) && StaticManifest().IsMatch(source.Text))
            .Select(source => source.Path)
            .ToArray();

        Assert.NotEmpty(modules);
    }

    [Fact]
    public void The_provider_type_rule_fires_on_a_seeded_neutral_type()
    {
        var findings = ProviderTypeFindings([("Seeded.cs", "public sealed class NftablesLeak { }")]).ToArray();

        Assert.Single(findings);
    }
}
