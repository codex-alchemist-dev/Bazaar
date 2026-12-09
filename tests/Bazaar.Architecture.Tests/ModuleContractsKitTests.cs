namespace Bazaar.Architecture.Tests;

/// <summary>
/// The module API contract kit (doc 49 section 8) is a shared test library. It may reference the module seams, but never
/// the server host or the server itself, so a module's contract tests cannot pull in host composition.
/// </summary>
public class ModuleContractsKitTests
{
    [Fact]
    public void Module_contract_kit_does_not_reference_the_server_or_host()
    {
        var project = File.ReadAllText(RepoPaths.ProjectFile("Bazaar.Testing.ModuleContracts"));

        Assert.DoesNotContain(@"Bazaar.Server\Bazaar.Server.csproj", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Bazaar.Server.Host", project, StringComparison.Ordinal);
    }
}
