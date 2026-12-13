using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Council.GcLine;

/// <summary>
/// Makes a Council round visible in its GC (docs/design/10-council-and-voting.md, "Visible vote line" [PROPOSED, 2026-12-13]; doc 06, "Visible pings").
/// It holds no table, tool or setting. Without the <c>gc-ping</c> module it posts nothing, and the vote and its private ballot requests are unchanged.
/// </summary>
public sealed class CouncilGcLineComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-gc-line",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["council"],
        Provides: ["feature:council-gc-line"],
        SoftDependsOn: ["gc-ping"],
        Description: "Posts a visible 'vote open' line, mentioning the voters, in the GC when a Council vote or follow-up round opens.",
        Tags: ["agents", "approvals"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<Bazaar.Server.Council.Service.ICouncilVoteAnnouncer>(sp => new GcVoteAnnouncer(() => sp.GetService<IGcPinger>()));
    }
}
