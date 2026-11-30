using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Doc 06 "Turn loop": there is one turn loop. Every reply goes inbox, lease, turn runner, GC post sink (so mention parsing and
/// loop guards apply). These scans fail if a second runner or a second reply path is added again.
/// </summary>
public sealed partial class SingleTurnLoopTests
{
    [GeneratedRegex(@"\b(?:class|record)\s+(\w*(?:TurnRunner|AgentResponder)\w*)\b")]
    private static partial Regex TypeDeclaration();

    private static IEnumerable<(string Path, string Name)> Declarations() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => TypeDeclaration().Matches(File.ReadAllText(f)).Select(m => (f, m.Groups[1].Value)));

    [Fact]
    public void Exactly_one_type_is_named_TurnRunner()
    {
        var runners = Declarations().Where(d => d.Name == "TurnRunner").ToList();
        Assert.Single(runners);
    }

    [Fact]
    public void There_is_one_TurnRunnerOptions_type()
    {
        Assert.Single(Declarations().Where(d => d.Name == "TurnRunnerOptions").ToList());
    }

    [Fact]
    public void There_is_no_direct_agent_responder()
    {
        Assert.Empty(Declarations().Where(d => d.Name.StartsWith("AgentResponder", StringComparison.Ordinal)).ToList());
    }
}
