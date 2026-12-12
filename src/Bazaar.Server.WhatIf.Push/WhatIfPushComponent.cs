using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WhatIf.Push;

/// <summary>
/// Binds <see cref="ISandboxRefPusher"/> (docs/design/26 "What If production bindings", PROPOSED): the host-side push of a sandbox branch from a git
/// bundle. Without the git remote transport the port degrades by name; without the checkout and remote settings every push says so and nothing is pushed.
/// </summary>
public sealed class WhatIfPushComponent : ICdaxModule
{
    private const string _module = "what-if-push";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: _module,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["what-if"],
        SoftDependsOn: ["git", "what-if-host"],
        Provides: ["feature:what-if-push"],
        Description: "Binds the What If sandbox ref pusher: a verified bundle is fetched into a host checkout and pushed with the host's credential.",
        Tags: ["company", "provider", "git"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var settings = WhatIfPushSettings.From(configuration);
        services.TryAddSingletonOrUnavailable<ISandboxRefPusher>(
            _module,
            "ref-pusher",
            [typeof(IGitRemoteTransport)],
            sp => new BundleRefPusher(settings, sp.GetService<IGitRemoteTransport>(), new ProcessPushGit()),
            part => new UnavailableRefPusher(part));
    }
}

/// <summary>The ref pusher when the git remote transport is not installed.</summary>
internal sealed class UnavailableRefPusher(DegradedPart part) : ISandboxRefPusher
{
    public Task<string> PushBundleAsync(string sandboxRef, Stream bundle, CancellationToken ct = default) => throw new PartUnavailableException(part);
}
