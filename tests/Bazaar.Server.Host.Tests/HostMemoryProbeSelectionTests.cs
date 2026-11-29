using Bazaar.Server.Host.Composition;
using Bazaar.Server.VmDensity.Linux;
using Bazaar.Server.VmDensity.Windows;

namespace Bazaar.Server.Host.Tests;

public class HostMemoryProbeSelectionTests
{
    [Fact]
    public void CreatesProbeForCurrentOs()
    {
        if (OperatingSystem.IsLinux())
        {
            Assert.IsType<LinuxHostMemoryProbe>(HostMemoryProbeSelection.CreateForCurrentOs());
        }
        else if (OperatingSystem.IsWindows())
        {
            Assert.IsType<WindowsHostMemoryProbe>(HostMemoryProbeSelection.CreateForCurrentOs());
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(HostMemoryProbeSelection.CreateForCurrentOs);
        }
    }
}
