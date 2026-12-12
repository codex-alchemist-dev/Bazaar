using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingReview.Sources;

/// <summary>
/// Binds the read ports of the review (<see cref="IReviewContextSources"/>): the PR diff from the registered clone, the board card, the card's
/// chat and the server's check run (docs/design/17, "Review context sources" [PROPOSED]). The reviewer model directory, the reviewer session
/// and the result sink stay unbound here.
/// </summary>
public sealed class CodingReviewSourcesComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-review-sources",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["coding-review", "coding-store", "coding-guest-host"],
        Provides: ["feature:coding-review-sources"],
        Description: "Reads the diff, board card, chat and check results a code review needs.",
        Tags: ["coding", "git"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var options = ReviewSourcesOptions.From(configuration);
        // Replace, not TryAdd: the harness host registers an "unavailable" stand-in for this port, and which module registers first must not matter.
        services.Replace(ServiceDescriptor.Singleton<IReviewContextSources>(sp => new ReviewContextSources(sp, options, sp.GetService<Microsoft.Extensions.Logging.ILogger<ReviewContextSources>>())));
    }
}
