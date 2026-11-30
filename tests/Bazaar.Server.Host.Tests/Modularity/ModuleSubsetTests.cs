namespace Bazaar.Server.Host.Tests.Modularity;

/// <summary>
/// The server distribution with one module removed (and the modules that hard-depend on it) still composes and builds: the
/// "every subset of size n-1" smoke for the module principle (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// </summary>
public sealed class ModuleSubsetTests
{
    [Theory]
    [MemberData(nameof(ModuleAloneTests.ModuleIds), MemberType = typeof(ModuleAloneTests))]
    public async Task Distribution_without_one_module_composes(string id)
    {
        var problems = await ModuleHarness.RunAsync(ModuleHarness.WithoutModule(id), start: false);

        Assert.True(problems.Count == 0, $"all modules except {id}:\n" + string.Join('\n', problems));
    }
}
