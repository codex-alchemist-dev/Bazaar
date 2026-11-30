using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The Issue Filer module (doc 70). It takes signals from sources, decides, redacts, rate limits and files through sinks, and keeps an
/// append-only ledger. Optional: shipped but off until the operator enables it, and filing stays off until consent is set. This first
/// slice holds the ledger writer contract; the pipeline, policy and settings land in later work packages (doc 70 section 16).
/// </summary>
public sealed class IssueFilerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:issue-filer"],
        EnabledByDefault: false,
        Description: "Files tracked issues from signals (crashes, Kodo incidents, loop-guard trips) through pluggable sinks, with consent, redaction, rate limits and an append-only ledger.",
        Tags: ["issues", "operations"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
    }
}
