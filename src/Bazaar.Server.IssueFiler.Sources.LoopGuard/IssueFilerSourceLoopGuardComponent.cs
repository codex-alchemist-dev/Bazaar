using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.IssueFiler.Sources.LoopGuard;

/// <summary>The loop-guard source provider (doc 70 section 10.5). Optional, and off until the owner enables <c>issuefiler.source.agent.loop_guard.enabled</c>.</summary>
public sealed class IssueFilerSourceLoopGuardComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-source-loop-guard",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer"],
        Provides: ["issue-filer-source:loop-guard"],
        EnabledByDefault: false,
        Description: "Reports tripped agent loop guards to the Issue Filer as aggregated issues with no agent identity.",
        Tags: ["issues", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIssueTemplate, LoopGuardIssueTemplate>());
        services.TryAddSingleton(sp => ActivatorUtilities.CreateInstance<LoopGuardIssueReporter>(sp));
        services.TryAddSingleton<ILoopGuardVersions, DefaultLoopGuardVersions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Bazaar.LoopGuard.Abstractions.ILoopTripObserver, LoopGuardTripObserver>());
    }
}
