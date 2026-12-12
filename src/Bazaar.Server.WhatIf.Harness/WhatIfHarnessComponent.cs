using Bazaar.Degradation;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gateway.SystemPolicy;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WhatIf.Harness;

/// <summary>
/// Binds <see cref="ISandboxHarness"/> (docs/design/26 "What If production bindings", PROPOSED): the tool loop a What If branch task runs in its
/// sandbox guest, as the system agent <c>bazaar-what-if</c>. It declares that agent's model whitelist from <c>Bazaar:WhatIf:Harness:Models</c>. A missing
/// gateway or guest channel directory degrades the port by name; an install with no source repository or no model ends every run as a failed branch.
/// </summary>
public sealed class WhatIfHarnessComponent : ICdaxModule
{
    private const string _module = "what-if-harness";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: _module,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["what-if"],
        SoftDependsOn: ["gateway", "vm-transport", "what-if-host"],
        Provides: ["feature:what-if-harness"],
        Description: "Binds the What If sandbox harness: a fixed-tool coding loop over the model gateway, run inside the sandbox guest.",
        Tags: ["company", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var settings = WhatIfHarnessSettings.From(configuration);
        services.AddSingleton(settings);
        services.AddSingleton<IHostGit, ProcessHostGit>();
        services.AddSingleton<ISystemAgentPolicySource>(new WhatIfPolicySource(settings));
        services.TryAddSingletonOrUnavailable<ISandboxHarness>(
            _module,
            "harness",
            [typeof(IModelGateway), typeof(IGuestChannelDirectory)],
            sp => new SandboxCodingHarness(
                sp.GetRequiredService<IModelGateway>(),
                sp.GetRequiredService<IGuestChannelDirectory>(),
                sp.GetRequiredService<WhatIfHarnessSettings>(),
                sp.GetRequiredService<IHostGit>(),
                sp.GetRequiredService<ILogger<SandboxCodingHarness>>(),
                sp.GetService<TimeProvider>()),
            part => new UnavailableHarness(part));
    }
}

/// <summary>Declares the <c>bazaar-what-if</c> system agent's whitelist. No models configured means nothing is declared and no run can call a model.</summary>
internal sealed class WhatIfPolicySource(WhatIfHarnessSettings settings) : ISystemAgentPolicySource
{
    public string AgentId => WhatIfHarnessSettings.SystemAgentId;

    public ValueTask<SystemAgentPolicyDeclaration?> DeclareAsync(CancellationToken cancellationToken = default)
    {
        if (settings.Models.Count == 0)
            return ValueTask.FromResult<SystemAgentPolicyDeclaration?>(null);
        var route = settings.EffectiveRoute;
        return ValueTask.FromResult<SystemAgentPolicyDeclaration?>(new SystemAgentPolicyDeclaration(AgentId, settings.Models, route));
    }
}

/// <summary>The harness when the gateway or the guest channel directory is not installed: every call says what is missing.</summary>
internal sealed class UnavailableHarness(DegradedPart part) : ISandboxHarness
{
    public Task PrepareWorkspaceAsync(SandboxHarnessRequest request, CancellationToken ct = default) => throw new PartUnavailableException(part);

    public Task<SandboxHarnessResult> RunTaskAsync(SandboxHarnessRequest request, CancellationToken ct = default) => throw new PartUnavailableException(part);

    public Task<SandboxReview> ReviewAsync(SandboxHarnessRequest request, CancellationToken ct = default) => throw new PartUnavailableException(part);
}
