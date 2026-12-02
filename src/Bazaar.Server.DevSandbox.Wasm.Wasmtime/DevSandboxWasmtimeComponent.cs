using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DevSandbox.Wasm.Wasmtime;

/// <summary>
/// The component for Bazaar.Server.DevSandbox.Wasm.Wasmtime: its manifest, and the AddServices call that registers it.
/// </summary>
public sealed class DevSandboxWasmtimeComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dev-sandbox-wasmtime",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["dev-sandbox"],
        Provides: ["feature:dev-sandbox-wasmtime"],
        Description: "Wasmtime runtime for the developer sandbox WebAssembly engine, with fuel metering and a memory cap.",
        Tags: ["coding", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarDevSandboxWasmtime();
    }
}
