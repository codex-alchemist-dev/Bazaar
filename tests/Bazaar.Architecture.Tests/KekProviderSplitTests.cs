using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Neutral-plus-provider rule for the KEK (audit P1 #4, DECISIONS-LOG round 39). The neutral KEK module owns the contract and the
/// <c>file</c> kind. Each other kind is a provider module that registers an <c>IKekProviderRegistration</c>, and only the host composes them.
/// </summary>
public class KekProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.Identity.Kek";

    /// <summary>The provider modules that must stay out of the neutral KEK module.</summary>
    internal static readonly string[] ProviderModules =
    [
        "Bazaar.Server.Identity.Kek.Dpapi",
        "Bazaar.Server.Identity.Kek.Tpm",
        "Bazaar.Server.Identity.Kek.Keyring",
        "Bazaar.Server.Identity.Kek.OpenBao",
    ];

    /// <summary>Vendor or OS packages that only a provider module may reference.</summary>
    internal static readonly string[] ProviderOnlyPackages = ["System.Security.Cryptography.ProtectedData"];

    [Fact]
    public void Neutral_kek_module_references_no_provider_module_and_no_os_package()
    {
        var csproj = RepoPaths.ProjectFile(_neutral);
        var references = ArchitectureRules.ProjectReferenceNames(csproj).ToHashSet(StringComparer.Ordinal);
        var packages = XDocument.Load(csproj).Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty).ToHashSet(StringComparer.Ordinal);

        var leaks = ProviderModules.Where(references.Contains)
            .Concat(ProviderOnlyPackages.Where(packages.Contains))
            .Concat(references.Where(n => n == "Bazaar.Secrets"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(leaks.Length == 0, "The neutral KEK module must not reference provider modules or their packages: " + string.Join(", ", leaks));
    }

    [Fact]
    public void Provider_modules_are_composed_only_by_the_host()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
                     .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name == "Bazaar.Server.Host" || ProviderModules.Contains(name))
            {
                continue;
            }

            offenders.AddRange(ArchitectureRules.ProjectReferenceNames(file).Where(ProviderModules.Contains).Select(p => $"{name} -> {p}"));
        }

        Assert.True(offenders.Count == 0, "Only Bazaar.Server.Host may reference a KEK provider module: " + string.Join(", ", offenders.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void Each_provider_module_exists_and_does_not_reference_the_host()
    {
        foreach (var module in ProviderModules)
        {
            var csproj = RepoPaths.ProjectFile(module);
            Assert.True(File.Exists(csproj), $"Missing provider module project {module}.");
            Assert.DoesNotContain("Bazaar.Server.Host", ArchitectureRules.ProjectReferenceNames(csproj));
        }
    }
}
