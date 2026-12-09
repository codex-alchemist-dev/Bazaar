using System.Reflection;
using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Sdk.Tests;

/// <summary>The Bazaar.Sdk public API contract (doc 49 section 8; the SDK is part of the public contract).</summary>
public sealed class SdkApiSurfaceContract : ModuleApiSurfaceContractTests
{
    protected override Assembly ModuleAssembly => typeof(Bazaar.Sdk.BazaarRequestException).Assembly;

    protected override ModuleApiVersion ApiVersion => new(1, 0, 0);

    protected override string SnapshotPath => ModuleContractPaths.ApiSnapshot("Bazaar.Sdk");
}
