using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// One owner per fun-system seam (doc 26). The Psych Ward and vent post belong to <c>Bazaar.Server.PsychWard</c>, the Mirror Agent
/// to <c>Bazaar.Server.Mirror</c>, Lucky to <c>Bazaar.Lucky</c>. A second ward, vent or Mirror implementation (the old
/// <c>Bazaar.Server.Fun</c> copies) must not come back: any type or file with one of those concept names outside its owner fails.
/// </summary>
public class FunSeamOwnershipTests
{
    private static readonly (string Concept, string[] OwnerPrefixes)[] _seams =
    [
        ("Ward", ["Bazaar.Server.PsychWard", "Bazaar.Server.OutcomeLedger"]),
        ("Vent", ["Bazaar.Server.PsychWard"]),
        ("Mirror", ["Bazaar.Server.Mirror"]),
    ];

    [Fact]
    public void Fun_module_holds_only_sidewalk()
    {
        foreach (var project in new[] { "Bazaar.Server.Fun", "Bazaar.Server.Fun.Abstractions" })
        {
            var files = Directory.EnumerateFiles(RepoPaths.SourceDirectory(project), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
            foreach (var file in files)
            {
                var text = File.ReadAllText(file);
                foreach (var (concept, _) in _seams)
                {
                    Assert.False(
                        Regex.IsMatch(Path.GetFileName(file), concept) || Regex.IsMatch(text, $@"\b(class|record|interface|enum|struct)\s+\w*{concept}\w*"),
                        $"{file} declares a {concept} type; the {concept} seam is owned by its own module, not Bazaar.Server.Fun.");
                }
            }
        }
    }

    [Fact]
    public void Ward_vent_and_mirror_services_are_declared_only_in_their_owner_projects()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var service = new Regex(@"\b(class|interface)\s+I?(PsychWardService|VentService|VentStore|WardStayStore|WardStateMachine|VentDrafter|MirrorEngine|MirrorService|MirrorStore)\b");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (rel.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || rel.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var project = rel.Split(Path.DirectorySeparatorChar)[0];
            var match = service.Match(File.ReadAllText(file));
            if (!match.Success)
            {
                continue;
            }

            var owned = _seams.Any(s => match.Value.Contains(s.Concept, StringComparison.Ordinal)
                && s.OwnerPrefixes.Any(o => project.StartsWith(o, StringComparison.Ordinal)));
            if (!owned)
            {
                offenders.Add($"{rel}: {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0, "Second implementation of a single-owner seam:\n" + string.Join('\n', offenders));
    }
}
