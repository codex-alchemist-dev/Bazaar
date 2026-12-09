using System.Reflection;
using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Contracts.Tests;

/// <summary>The Bazaar.Contracts public API contract (doc 49 section 8; contracts are part of the public contract).</summary>
public sealed class ContractsApiSurfaceContract : ModuleApiSurfaceContractTests
{
    protected override Assembly ModuleAssembly => typeof(Bazaar.Contracts.AssemblyMarker).Assembly;

    protected override ModuleApiVersion ApiVersion => new(1, 2, 0);

    protected override string SnapshotPath => ModuleContractPaths.ApiSnapshot("Bazaar.Contracts");
}
