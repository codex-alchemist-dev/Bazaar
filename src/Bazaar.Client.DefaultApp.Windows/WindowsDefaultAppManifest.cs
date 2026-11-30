using Cdax.Core;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>The Windows default-app provider's manifest (doc 28, "OS integration"). It registers per-user handlers only.</summary>
public static class WindowsDefaultAppManifest
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "default-app-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["client:default-app:provider:windows"],
        Description: "Windows provider for per-user default-app registration: a ProgID and capabilities under HKCU, and a link to Settings, never UserChoice.",
        Tags: ["client", "os-integration", "provider"]);
}
