using Bazaar.Contracts.Modules;

namespace Bazaar.Sdk;

/// <summary>
/// The manifest of the SDK module (docs/design/41-client-gui-customization-and-dsl.md section 8). The SDK is a library other programs
/// compile against, so it registers no panes, commands or settings and asks for no capabilities. It declares the manifest so
/// a host or an installer can read its id, version and the contract version it was built against.
/// </summary>
public static class SdkManifest
{
    /// <summary>The module id.</summary>
    public const string Id = "bazaar.sdk";

    /// <summary>The manifest.</summary>
    public static ModuleManifest Manifest { get; } = new(
        Id: Id,
        Version: ProductVersionText(),
        ContractVersion: 1,
        PaneKinds: [],
        Commands: [],
        SettingKeys: [],
        Capabilities: [],
        Isolation: ModuleIsolation.InProcessCompiled,
        Host: new HostRequirements(HostRequirements.CurrentSchemaVersion, ["windows", "linux", "android"], ["x64", "arm64"], []),
        EnabledByDefault: false);

    private static string ProductVersionText()
    {
        var version = typeof(SdkManifest).Assembly.GetName().Version;
        return version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }
}
