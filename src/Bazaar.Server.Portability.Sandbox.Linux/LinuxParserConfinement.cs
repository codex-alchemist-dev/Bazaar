using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// Linux provider: the child runs in its own session and process group (killed as a group), under <c>prlimit</c> CPU,
/// and core-dump limits, and in a new network namespace through <c>unshare</c> when the host allows it.
/// Tools are looked up on the usual paths; a missing tool means that item is reported as not applied, never silently
/// assumed. Filesystem read and write confinement and a child-process cap are not applied here (see the doc 44 status note).
/// The Host composes it through <see cref="LinuxParserConfinementProvider"/> (DECISIONS-LOG round 39).
/// </summary>
public sealed partial class LinuxParserConfinement : IParserConfinement
{
    public const string ItemNoNetwork = ConfinementItems.NoNetwork;
    public const string ItemCpuLimit = ConfinementItems.CpuLimit;
    public const string ItemNoFileWrites = ConfinementItems.NoFileWrites;
    public const string ItemNoCoreDumps = ConfinementItems.NoCoreDumps;
    public const string ItemGroupKill = ConfinementItems.GroupKill;
    public const string ItemNoChildProcesses = ConfinementItems.NoChildProcesses;
    public const string ItemFileReadScope = ConfinementItems.FileReadScope;

    private const int _sigkill = 9;
    private static readonly string[] _binDirs = ["/usr/bin", "/bin", "/usr/sbin", "/sbin"];
    private static readonly Lazy<string[]?> _networkFlags = new(ProbeNetworkFlags);

    public string Name => "linux-rlimit-unshare";

    public ConfinementPlan Prepare(ConfinementLimits limits, LaunchCommand command)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(command);

        var applied = new List<string>();
        var notApplied = new List<string>();
        var prefix = new List<string>();
        var ownsGroup = false;

        if (Find("setsid") is { } setsid)
        {
            // setsid execs without forking when the caller is not a group leader, so the pid the runner holds is the child's.
            prefix.AddRange([setsid, "-w", "--"]);
            applied.Add(ItemGroupKill);
            ownsGroup = true;
        }
        else
        {
            notApplied.Add(ItemGroupKill);
        }

        if (limits.NoNetwork)
        {
            if (Find("unshare") is { } unshare && _networkFlags.Value is { } flags)
            {
                prefix.Add(unshare);
                prefix.AddRange(flags);
                prefix.Add("--");
                applied.Add(ItemNoNetwork);
            }
            else
            {
                notApplied.Add(ItemNoNetwork);
            }
        }

        if (Find("prlimit") is { } prlimit)
        {
            prefix.Add(prlimit);
            prefix.Add("--cpu=" + limits.CpuSeconds);
            prefix.Add("--core=0");
            applied.Add(ItemCpuLimit);
            applied.Add(ItemNoCoreDumps);
            prefix.Add("--");
        }
        else
        {
            notApplied.Add(ItemCpuLimit);
            notApplied.Add(ItemNoCoreDumps);
        }

        // A zero file-size limit would stop file writes, but it kills the .NET runtime at startup (its W^X memory
        // allocator grows a memfd), so it is not used. File-write confinement stays unapplied on Linux.
        if (limits.NoFileWrites) notApplied.Add(ItemNoFileWrites);

        if (limits.NoChildProcesses) notApplied.Add(ItemNoChildProcesses);
        notApplied.Add(ItemFileReadScope);

        var launch = prefix.Count == 0
            ? command
            : new LaunchCommand(prefix[0], [.. prefix.Skip(1), command.FileName, .. command.Arguments]);
        return new ConfinementPlan(launch, applied, notApplied)
        {
            AttachAfterStart = process => new LinuxProcessGuard(process, ownsGroup),
        };
    }

    private static string? Find(string tool)
    {
        foreach (var dir in _binDirs)
        {
            var path = Path.Combine(dir, tool);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>Finds the unshare flags that work on this host (plain, then with a user namespace), or null when neither does.</summary>
    private static string[]? ProbeNetworkFlags()
    {
        if (Find("unshare") is not { } unshare) return null;
        foreach (var flags in new[] { new[] { "--net" }, new[] { "--user", "--map-root-user", "--net" } })
        {
            try
            {
                var info = new ProcessStartInfo(unshare) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
                foreach (var flag in flags) info.ArgumentList.Add(flag);
                info.ArgumentList.Add("true");
                using var probe = Process.Start(info);
                if (probe is null) continue;
                if (!probe.WaitForExit(TimeSpan.FromSeconds(5)))
                {
                    probe.Kill(entireProcessTree: true);
                    continue;
                }
                if (probe.ExitCode == 0) return flags;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // Try the next flag set.
            }
        }
        return null;
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SendSignal(int processId, int signal);

    internal static IProcessGuard CreateGuard(Process process, bool ownsGroup) => new LinuxProcessGuard(process, ownsGroup);

    private sealed class LinuxProcessGuard : IProcessGuard
    {
        private readonly Process _process;
        private readonly bool _ownsGroup;

        public LinuxProcessGuard(Process process, bool ownsGroup)
        {
            _process = process;
            _ownsGroup = ownsGroup;
        }

        public void KillTree()
        {
            try
            {
                // Once the child has exited it may have been reaped, and its pid could belong to an unrelated process or group
                // by now. So the group is signalled only while the child is still ours. The cost: descendants that outlive an
                // already-exited leader are not reached from here.
                if (_process.HasExited) return;
                // A negative pid signals the whole process group; ESRCH (group already empty) is harmless.
                if (_ownsGroup) _ = SendSignal(-_process.Id, _sigkill);
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
            {
                // Already gone, or the OS refused.
            }
        }

        public void Dispose()
        {
        }
    }
}
