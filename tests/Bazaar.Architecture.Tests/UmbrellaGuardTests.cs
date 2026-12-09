using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The Bazaar.Server umbrella is gone (BAZAAR-COMPONENTS section 3.5, PROPOSED): a project names the Abstractions it uses and never a
/// catch-all core. It must not come back as a directory, a project file or a reference.
/// </summary>
public class UmbrellaGuardTests
{
    private static readonly string[] _roots = ["src", "tests"];

    private static IEnumerable<string> AllProjectFiles() =>
        _roots
            .Select(d => Path.Combine(RepoPaths.Root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.csproj", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    internal static IEnumerable<string> ReferencesTo(string csprojText, string project) =>
        XDocument.Parse(csprojText).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension((e.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/')))
            .Where(n => n == project);

    [Fact]
    public void The_umbrella_project_does_not_exist() =>
        Assert.False(Directory.Exists(Path.Combine(RepoPaths.Root, "src", "Bazaar.Server")), "src/Bazaar.Server must not return (section 3.5).");

    [Fact]
    public void No_project_references_the_umbrella()
    {
        var offenders = AllProjectFiles()
            .Where(f => ReferencesTo(File.ReadAllText(f), "Bazaar.Server").Any())
            .Select(f => Path.GetRelativePath(RepoPaths.Root, f))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(offenders.Length == 0, "Reference the Abstractions you use, not Bazaar.Server:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void Reference_scan_flags_a_seeded_umbrella_reference()
    {
        var seeded = "<Project><ItemGroup><ProjectReference Include=\"..\\Bazaar.Server\\Bazaar.Server.csproj\" /><ProjectReference Include=\"..\\Bazaar.Server.Host\\Bazaar.Server.Host.csproj\" /></ItemGroup></Project>";
        Assert.Single(ReferencesTo(seeded, "Bazaar.Server"));
    }
}
