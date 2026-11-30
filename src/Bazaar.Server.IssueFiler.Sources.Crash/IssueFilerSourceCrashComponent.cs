using Bazaar.Server.Diagnostics;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.IssueFiler.Sources.Crash;

/// <summary>
/// The crash source provider for the Issue Filer (doc 70 section 10). Optional and inert until <c>issuefiler.source.crash.enabled</c> is
/// on, in which case doc 43's inline GitHub filer steps aside and crash filing goes through the Issue Filer.
/// </summary>
public sealed class IssueFilerSourceCrashComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-source-crash",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer"],
        Provides: ["issue-filer-source:crash"],
        EnabledByDefault: false,
        Description: "Carries out doc 43's crash filing decisions through the Issue Filer: consent, redaction gate, sink, ledger.",
        Tags: ["issues", "crash"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IExternalCrashIssueFiler>(sp => ActivatorUtilities.CreateInstance<IssueFilerCrashIssueFiler>(sp));
    }
}
