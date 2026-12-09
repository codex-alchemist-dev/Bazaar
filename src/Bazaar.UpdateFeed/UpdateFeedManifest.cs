using Cdax.Core;

namespace Bazaar.UpdateFeed;

/// <summary>The update feed's component manifest (module manifest rule); the component class in the Component project exposes it.</summary>
public static class UpdateFeedManifest
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest Value { get; } = new(
        Id: "update-feed",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:update-feed"],
        SoftDependsOn: ["identity-signing", "module-rebuild", "rollout", "release-sbom"],
        EnabledByDefault: false,
        Description: "Serves the signed client update feed and publishes a client build set to it.",
        Tags: ["platform", "optional"]);
}
