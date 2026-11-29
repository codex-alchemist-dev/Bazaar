using Bazaar.Client.Calcinato.Pty;
using Bazaar.Client.Terminal.Calcinato;

namespace Bazaar.Client.Terminal.Tests.Calcinato;

/// <summary>The text-mode head picks the PTY provider for its OS (the neutral PTY project no longer selects).</summary>
public sealed class TerminalPtyBackendTests
{
    [Fact]
    public void Linux_gets_the_unix_backend()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The Unix PTY backend is chosen on Linux only.");
        }

        Assert.IsType<UnixPtyBackend>(TerminalPtyBackend.Create());
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_10_1809_or_later_gets_the_conpty_backend()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            Assert.Skip("ConPTY is chosen on Windows 10 build 17763 or later only.");
        }

        Assert.IsType<ConPtyBackend>(TerminalPtyBackend.Create());
    }

    [Fact]
    public void Other_systems_get_the_unsupported_placeholder()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            Assert.Skip("This system has a PTY provider.");
        }

        var backend = TerminalPtyBackend.Create();

        Assert.IsType<UnsupportedPtyBackend>(backend);
        Assert.False(backend.IsSupported);
    }
}
