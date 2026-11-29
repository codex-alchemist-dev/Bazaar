using System.Globalization;
using Bazaar.Server.BrowserPool.Abstractions;

namespace Bazaar.Server.BrowserPool.LinuxHost;

/// <summary>
/// The Linux launch wrapper: <c>systemd-run --scope</c> with the per-session memory, processor and task limits. It is the argv the
/// neutral pool used to build itself, moved here unchanged, so the launch on Linux with the default options is the same list as before.
/// Nothing goes through a shell; the values are the validated integers from the pool options.
/// </summary>
public sealed class SystemdRunLaunchWrapper : IPoolLaunchWrapper
{
    /// <summary>The program name, found on the search path, that runs the scope.</summary>
    public const string Program = "systemd-run";

    /// <inheritdoc />
    public IReadOnlyList<string> ScopePrefix(PoolLaunchLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var prefix = new List<string> { Program, "--scope", "--quiet", "--collect" };
        if (limits.MemoryMaxMb > 0)
        {
            prefix.AddRange(["-p", "MemoryMax=" + Invariant(limits.MemoryMaxMb) + "M", "-p", "MemorySwapMax=0"]);
        }

        if (limits.CpuQuotaPercent > 0)
        {
            prefix.AddRange(["-p", "CPUQuota=" + Invariant(limits.CpuQuotaPercent) + "%"]);
        }

        prefix.AddRange(["-p", "TasksMax=" + Invariant(limits.TasksMax), "--"]);
        return prefix;
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
