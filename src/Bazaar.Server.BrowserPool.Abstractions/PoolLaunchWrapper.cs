namespace Bazaar.Server.BrowserPool.Abstractions;

/// <summary>
/// The per-session limits a launch wrapper may apply: memory and processor time (cgroup-style ceilings) and the task count. Zero
/// means no limit for memory and processor time; the task count is always set.
/// </summary>
/// <param name="MemoryMaxMb">The memory ceiling in MB, or 0 for none.</param>
/// <param name="CpuQuotaPercent">The processor ceiling as a percentage of one core, or 0 for none.</param>
/// <param name="TasksMax">The most processes and threads one session may have.</param>
public sealed record PoolLaunchLimits(int MemoryMaxMb, int CpuQuotaPercent, int TasksMax);

/// <summary>
/// The platform's wrapper around one browser launch: a program and its arguments that run the launch inside a scope with the
/// <see cref="PoolLaunchLimits"/> applied. The pool's neutral command line never names a platform program; a provider module (for
/// example the Linux host, with <c>systemd-run</c>) registers the implementation. The pool calls it only when the options ask for a
/// wrapper; with the wrapper missing the pool refuses the launch rather than running it unwrapped.
/// </summary>
public interface IPoolLaunchWrapper
{
    /// <summary>The argv that comes before the launch's own program, ending with whatever separator the wrapper needs.</summary>
    IReadOnlyList<string> ScopePrefix(PoolLaunchLimits limits);
}
