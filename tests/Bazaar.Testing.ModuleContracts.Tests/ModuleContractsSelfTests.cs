using Bazaar.Server.Modules.Health;
using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

/// <summary>The base contract classes run against a conforming sample module, so they are exercised by this project.</summary>
public sealed class SampleModuleHealthContract : ModuleHealthContractTests
{
    protected override ModuleHealthDeclaration Declaration => new(
        "sample",
        [ModuleHealthProbe.Liveness, ModuleHealthProbe.Readiness, ModuleHealthProbe.Dependencies, ModuleHealthProbe.SelfTest]);
}

public sealed class SampleModuleSurfaceContract : ModuleApiSurfaceContractTests
{
    protected override ApiSnapshot Current => new(new ModuleApiVersion(1, 0, 0), [new ApiMember("T:Sample.Thing")]);
}
