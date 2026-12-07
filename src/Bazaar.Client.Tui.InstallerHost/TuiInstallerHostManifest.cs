using Cdax.Core;

namespace Bazaar.Client.Tui.InstallerHost;

/// <summary>
/// The manifest of the installer program (doc 58 work package 4, "each with its own manifest"). It states what the program provides and
/// what it needs from the server's setup module. It is a separate process from the server and from the resident program, and it exits
/// once setup is done.
/// </summary>
public static class TuiInstallerHostManifest
{
    public static ComponentManifest Definition { get; } = new(
        Id: "tui-installer-host",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["setup"],
        Provides: ["feature:server-tui-installer"],
        SoftDependsOn: [],
        Description: "Runs the terminal installer for the server.",
        Tags: ["client", "installer"]);
}
