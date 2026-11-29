namespace Bazaar.Architecture.Tests;

/// <summary>
/// Abstractions projects are provider-neutral contracts. They must not reference a concrete provider package (a UI toolkit, a
/// database driver, a git engine, a platform-only library). ModuleNeutralityTests bans the exact Npgsql and LibGit2Sharp packages;
/// this rule widens that list by package-name prefix to the other provider libraries in use. It has no baseline: zero offenders
/// is the rule, and the current tree has none.
/// </summary>
public class NeutralPackageBanTests
{
    /// <summary>Package-name prefixes an Abstractions project must never reference.</summary>
    internal static readonly string[] BannedProviderPackagePrefixes =
    [
        "Avalonia",
        "Npgsql",
        "LibGit2Sharp",
        "MimeKit",
        "Fido2",
        "Velopack",
        "OnnxRuntime",
        "Microsoft.Data.Sqlite",
        "Microsoft.Data.SqlClient",
        "Microsoft.Win32",
        "Microsoft.Extensions.Hosting.WindowsServices",
    ];

    /// <summary>True when a package name matches a banned provider prefix.</summary>
    internal static bool IsBannedProviderPackage(string package) =>
        BannedProviderPackagePrefixes.Any(p => package.Equals(p, StringComparison.Ordinal)
            || package.StartsWith(p + ".", StringComparison.Ordinal));

    /// <summary>Banned provider packages referenced by Abstractions projects, as "project -> package" lines, in order.</summary>
    internal static IEnumerable<string> AbstractionsProviderPackageFindings(IEnumerable<string> csprojPaths) =>
        csprojPaths
            .Where(f => Path.GetFileNameWithoutExtension(f).EndsWith(".Abstractions", StringComparison.Ordinal))
            .SelectMany(f => System.Xml.Linq.XDocument.Load(f)
                .Descendants("PackageReference")
                .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                .Where(IsBannedProviderPackage)
                .Select(p => $"{Path.GetFileNameWithoutExtension(f)} -> {p}"))
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> AllCsprojs() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    [Fact]
    public void Abstractions_reference_no_provider_package()
    {
        var findings = AbstractionsProviderPackageFindings(AllCsprojs()).ToArray();

        Assert.True(
            findings.Length == 0,
            "Abstractions projects must stay provider-neutral (docs/design/40). Move the provider call into a provider project. Found:\n"
            + string.Join('\n', findings));
    }

    /// <summary>Seeded self-check: a planted Abstractions project with a banned package is flagged, a neutral one is not.</summary>
    [Fact]
    public void Seeded_provider_package_in_abstractions_is_flagged()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bazaar-neutral-ban-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bad = Path.Combine(dir, "Seeded.Feature.Abstractions.csproj");
            var good = Path.Combine(dir, "Seeded.Clean.Abstractions.csproj");
            var impl = Path.Combine(dir, "Seeded.Feature.csproj");
            File.WriteAllText(bad, """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Npgsql" /><PackageReference Include="Avalonia.Controls" /></ItemGroup></Project>""");
            File.WriteAllText(good, """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.Extensions.Logging.Abstractions" /></ItemGroup></Project>""");
            File.WriteAllText(impl, """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Npgsql" /></ItemGroup></Project>""");

            Assert.Equal(
                ["Seeded.Feature.Abstractions -> Avalonia.Controls", "Seeded.Feature.Abstractions -> Npgsql"],
                AbstractionsProviderPackageFindings([bad, good, impl]).ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
