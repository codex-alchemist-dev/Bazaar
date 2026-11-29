using Bazaar.Client.Calcinato.Abstractions;
using Bazaar.Client.Calcinato.Pty;

namespace Bazaar.Client.Terminal.Calcinato;

/// <summary>
/// Picks the PTY provider for the text-mode console head (doc 55, section 3; DECISIONS-LOG round 39). The neutral PTY
/// project selects nothing: this head does. ConPTY on Windows 10 build 17763 or later, the Unix PTY on Linux, and the
/// unsupported placeholder elsewhere.
/// </summary>
public static class TerminalPtyBackend
{
    /// <summary>Returns the backend for the OS this head runs on.</summary>
    public static IPtyBackend Create()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return new ConPtyBackend();
        }

        if (OperatingSystem.IsLinux())
        {
            return new UnixPtyBackend();
        }

        return new UnsupportedPtyBackend();
    }
}
