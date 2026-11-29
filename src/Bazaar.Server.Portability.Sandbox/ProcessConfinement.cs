using System.ComponentModel;
using System.Diagnostics;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>Kills the child and its descendants with the framework tree kill. Never throws.</summary>
internal sealed class ProcessTreeGuard : IProcessGuard
{
    private readonly Process _process;

    public ProcessTreeGuard(Process process)
    {
        _process = process;
    }

    public void KillTree()
    {
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException)
        {
            // Already gone, or the OS refused; the runner's wait then reports the real state.
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// The neutral fallback, used when the Host composes no OS provider (DECISIONS-LOG round 39: providers are separate modules, and this
/// assembly holds no OS code). Only the wall-clock timeout and the tree kill apply. Every confinement item is reported as not applied,
/// so <see cref="ParserSandboxOptions.RequireFullConfinement"/> refuses to run: a missing provider never means no confinement silently.
/// </summary>
public sealed class TreeKillOnlyConfinement : IParserConfinement
{
    public string Name => "tree-kill-only";

    public ConfinementPlan Prepare(ConfinementLimits limits, LaunchCommand command)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(command);
        return new ConfinementPlan(
            command,
            [ConfinementItems.ProcessTreeKill],
            [.. ItemsNotConfined(limits)]);
    }

    /// <summary>Every item a provider would be asked to cover for these limits. None is applied here.</summary>
    private static IEnumerable<string> ItemsNotConfined(ConfinementLimits limits)
    {
        if (limits.NoNetwork) yield return ConfinementItems.NoNetwork;
        yield return ConfinementItems.CpuLimit;
        if (limits.NoFileWrites) yield return ConfinementItems.NoFileWrites;
        yield return ConfinementItems.NoCoreDumps;
        yield return ConfinementItems.GroupKill;
        if (limits.NoChildProcesses) yield return ConfinementItems.NoChildProcesses;
        yield return ConfinementItems.FileReadScope;
    }
}
