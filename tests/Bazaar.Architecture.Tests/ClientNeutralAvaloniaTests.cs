using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Client feature modules are neutral (audit P2 #11, doc 41b sections 2 and 3). A neutral module references no Avalonia package
/// and no <c>.Avalonia</c> project; its views and pane registration live in a sibling <c>Bazaar.Client.&lt;Name&gt;.Avalonia</c>
/// project. Heads and shells are exempt because they are Avalonia by design.
/// Modules not yet split are listed in client-avalonia-baseline.txt. That list only shrinks: a new offender fails, and a listed
/// module that is now clean must be removed from the list.
/// </summary>
public class ClientNeutralAvaloniaTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/client-avalonia-baseline.txt";

    /// <summary>Heads, shells and the core that are Avalonia by design (doc 41b section 2).</summary>
    internal static readonly string[] ExemptProjects =
    [
        "Bazaar.Client.Core",
        "Bazaar.Client.Windows",
        "Bazaar.Client.Linux",
        "Bazaar.Client.Android",
        "Bazaar.Client.Launcher",
        "Bazaar.Client.LayoutHost",
        "Bazaar.Client.Shell",
        "Bazaar.Client.Mobile",
        "Bazaar.Client.DesktopChrome",
    ];

    /// <summary>
    /// Athanor editor providers that are Avalonia by design: each one is an Avalonia control provider for the Athanor module
    /// (doc 41 4.15). Kept separate from the shrinking baseline so the rule stays explicit and documented.
    /// </summary>
    internal static readonly string[] ProviderProjects =
    [
        "Bazaar.Client.Athanor.AvaloniaEdit",
        "Bazaar.Client.Athanor.WebView2",
    ];

    private static bool IsAvaloniaSide(string name) =>
        name.EndsWith(".Avalonia", StringComparison.Ordinal) || name.Contains(".Avalonia.", StringComparison.Ordinal);

    private static HashSet<string> Offenders()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var src = Path.Combine(RepoPaths.Root, "src");
        foreach (var csproj in Directory.EnumerateFiles(src, "Bazaar.Client.*.csproj", SearchOption.AllDirectories)
                     .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")))
        {
            var name = Path.GetFileNameWithoutExtension(csproj);
            if (IsAvaloniaSide(name) || ExemptProjects.Contains(name, StringComparer.Ordinal) || ProviderProjects.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            var avaloniaPackage = XDocument.Load(csproj).Descendants("PackageReference")
                .Any(e => e.Attribute("Include")?.Value == "Avalonia");
            var avaloniaProject = ArchitectureRules.ProjectReferenceNames(csproj).Any(IsAvaloniaSide);
            if (avaloniaPackage || avaloniaProject)
            {
                found.Add(name);
            }
        }

        return found;
    }

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Neutral_client_modules_reference_no_avalonia()
    {
        var added = Offenders().Except(Baseline()).Order(StringComparer.Ordinal).ToArray();

        Assert.True(added.Length == 0, "New client module references Avalonia. Split it into <Name> and <Name>.Avalonia:\n" + string.Join('\n', added));
    }

    [Fact]
    public void Baseline_has_no_stale_entries()
    {
        var stale = Baseline().Except(Offenders()).Order(StringComparer.Ordinal).ToArray();

        Assert.True(stale.Length == 0, $"Remove these lines from {_baselineFile} (split or clean now):\n" + string.Join('\n', stale));
    }
}
