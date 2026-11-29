namespace Bazaar.Server.BrowserPool.Abstractions;

/// <summary>
/// The pool VM host's programs, directories and probe settings, as the pool VM image needs them to build its requirements list and
/// provisioning script. A provider host (the Linux host) implements it and the host registers it; the image module reads it through
/// this port and never references the provider project.
/// </summary>
public interface IPoolHostPaths
{
    /// <summary>The <c>nft</c> program.</summary>
    string NftPath { get; }

    /// <summary>The <c>bazaar-pool-spawn</c> helper, or null when no DevTools pipe is used.</summary>
    string? PoolSpawnHelperPath { get; }

    /// <summary>The root-only directory the DevTools FIFOs are made in.</summary>
    string PipeDirectory { get; }

    /// <summary>Whether the firewall probe runs before each launch.</summary>
    bool ProbeEnabled { get; }

    /// <summary>The binary the probe connects with, or null to use <see cref="PoolSpawnHelperPath"/>.</summary>
    string? ProbeToolPath { get; }

    /// <summary>The <c>setpriv</c> program the probe runs under.</summary>
    string SetprivPath { get; }

    /// <summary>The <c>nsenter</c> program the probe uses.</summary>
    string NsenterPath { get; }
}
