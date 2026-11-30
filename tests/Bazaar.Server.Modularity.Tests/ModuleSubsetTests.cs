namespace Bazaar.Server.Modularity.Tests;

/// <summary>
/// The server distribution with one module removed (and the modules that hard-depend on it) still composes and builds: the
/// "every subset of size n-1" smoke for the module principle (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// </summary>
public sealed class ModuleSubsetTests
{
    private static readonly Lazy<Task<HashSet<string>>> _baseline = new(async () =>
        (await ModuleHarness.RunAsync(ModuleHarness.All.ToArray(), start: false)).Select(Key).ToHashSet(StringComparer.Ordinal));

    /// <summary>The part of a problem before its first colon: what failed, not why. A removed module that breaks something already failing is not new.</summary>
    private static string Key(string problem) => problem[..Math.Max(problem.IndexOf(':', StringComparison.Ordinal), 0)];

    [Theory]
    [MemberData(nameof(ModuleAloneTests.ModuleIds), MemberType = typeof(ModuleAloneTests))]
    public async Task Distribution_without_one_module_composes(string id)
    {
        // Without a database the full distribution already cannot resolve its stores. Only problems that appear when this
        // module is removed count.
        var baseline = await _baseline.Value;
        var problems = (await ModuleHarness.RunAsync(ModuleHarness.WithoutModule(id), start: false)).Where(p => !baseline.Contains(Key(p))).ToArray();

        Assert.True(problems.Length == 0, $"all modules except {id}:\n" + string.Join('\n', problems));
    }
}
