using System.Globalization;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.OpsFeed.Abstractions;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.OpsFeed;

/// <summary>Reads <see cref="OpsFeedOptions"/> from configuration: safe defaults, a bad value falls back, the poll interval is clamped.</summary>
internal static class OpsFeedOptionsReader
{
    /// <summary>How many log lines wait for the writer; the oldest is dropped past this.</summary>
    public const int QueueCapacity = 2048;

    public static OpsFeedOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var level = Enum.TryParse<OpsLogLevel>(configuration[OpsFeedOptions.LogMinimumLevelKey], ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : OpsLogLevel.Information;
        var seconds = int.TryParse(configuration[OpsFeedOptions.KodoPollSecondsKey], NumberStyles.None, CultureInfo.InvariantCulture, out var s)
            ? Math.Clamp(s, OpsFeedOptions.MinKodoPollSeconds, OpsFeedOptions.MaxKodoPollSeconds)
            : OpsFeedOptions.DefaultKodoPollSeconds;
        return new OpsFeedOptions(bool.TryParse(configuration[OpsFeedOptions.EnabledKey], out var enabled) && enabled, level, seconds);
    }
}
