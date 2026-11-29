using Bazaar.Server.VmDensity.Abstractions;
using Bazaar.Server.VmDensity.Linux;
using Bazaar.Server.VmDensity.Windows;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Chooses the host memory probe for the operating system the server runs on. The Linux and Windows probes are separate provider
/// modules (DECISIONS-LOG round 39); the host composes the one for its OS.
/// </summary>
internal static class HostMemoryProbeSelection
{
    /// <summary>Creates the Linux or Windows probe.</summary>
    /// <exception cref="PlatformNotSupportedException">On any other operating system.</exception>
    public static IHostMemoryProbe CreateForCurrentOs()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxHostMemoryProbe();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsHostMemoryProbe();
        }

        throw new PlatformNotSupportedException("No host memory probe exists for this operating system.");
    }
}
