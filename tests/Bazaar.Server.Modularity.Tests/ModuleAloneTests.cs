namespace Bazaar.Server.Modularity.Tests;

/// <summary>
/// Module principle (owner, 2026-11-30): every module works to the extent it can without its dependencies. Each module is
/// composed with only the modules it hard-depends on. It must register, build, start and stop; a part that needs a module that
/// is not there is unavailable, never a crash (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// </summary>
public sealed class ModuleAloneTests
{
    public static TheoryData<string> ModuleIds()
    {
        var data = new TheoryData<string>();
        foreach (var id in ModuleHarness.All.Select(m => m.Manifest.Id).Order(StringComparer.Ordinal))
        {
            data.Add(id);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModuleIds))]
    public async Task Module_starts_alone_with_only_its_hard_dependencies(string id)
    {
        var closure = ModuleHarness.HardClosure(id);
        var problems = ModuleHarness.Foreign(closure, await ModuleHarness.RunAsync(closure, start: true));

        Assert.True(problems.Count == 0, $"{id} alone:\n" + string.Join('\n', problems));
    }
}
