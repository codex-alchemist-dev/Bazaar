using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.BrowserPool.LinuxHost;

/// <summary>
/// Ignores <see cref="BrowserPoolOptions.UseSystemdRun"/> on a host that is not Linux. systemd-run exists only on Linux and its wrapper is
/// registered only by this component, so the setting has nothing to wrap with there. Without this, the default (true) would refuse every
/// launch on Windows. The setting is ignored, not refused: the option is turned off and one line says so.
/// </summary>
internal sealed partial class IgnoreSystemdRunOffLinux(ILogger<BrowserPoolOptions> logger) : IPostConfigureOptions<BrowserPoolOptions>
{
    /// <inheritdoc />
    public void PostConfigure(string? name, BrowserPoolOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.UseSystemdRun)
        {
            return;
        }

        options.UseSystemdRun = false;
        LogIgnored(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Bazaar:BrowserPool:UseSystemdRun is ignored on this host: systemd-run exists only on Linux, so browser launches run without a scope wrapper.")]
    private static partial void LogIgnored(ILogger logger);
}
