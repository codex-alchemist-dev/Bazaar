namespace Bazaar.Architecture.Tests;

/// <summary>
/// DECISIONS-LOG round 39: the host memory probe is split by operating system. The neutral Abstractions project holds the port and
/// the shared exception and no OS code. The Linux and Windows probes are separate provider projects that reference the abstractions
/// only, and the host composes the one for its OS. Bazaar.Server.Host references no mixed probe project.
/// </summary>
public class VmDensityProviderSplitTests
{
    private const string _abstractions = "Bazaar.Server.VmDensity.Abstractions";
    private const string _linux = "Bazaar.Server.VmDensity.Linux";
    private const string _windows = "Bazaar.Server.VmDensity.Windows";
    private const string _host = "Bazaar.Server.Host";

    private static readonly string[] _providers = [_linux, _windows];

    /// <summary>The neutral Abstractions project references no provider module.</summary>
    [Fact]
    public void Neutral_abstractions_reference_no_probe_provider()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_abstractions)).ToArray();

        Assert.Empty(references.Intersect(_providers, StringComparer.Ordinal));
    }

    /// <summary>A probe provider references the abstractions and Cdax only, never a sibling provider.</summary>
    [Fact]
    public void Probe_providers_reference_only_abstractions_and_platform()
    {
        foreach (var provider in _providers)
        {
            var bad = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(provider))
                .Where(r => r != _abstractions && r != "Bazaar.Server.Modules.Abstractions" && !r.StartsWith("Cdax.", StringComparison.Ordinal))
                .ToArray();

            Assert.True(bad.Length == 0, $"{provider} references {string.Join(", ", bad)}; a provider references the neutral contracts only.");
        }
    }

    /// <summary>The host composes both probe providers, and the retired mixed project is gone.</summary>
    [Fact]
    public void Host_composes_both_probe_providers_and_not_the_mixed_project()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_host)).ToArray();

        Assert.Contains(_linux, references);
        Assert.Contains(_windows, references);
        Assert.DoesNotContain("Bazaar.Server.VmDensity.HostProbes", references);
        Assert.False(Directory.Exists(RepoPaths.SourceDirectory("Bazaar.Server.VmDensity.HostProbes")));
    }
}
