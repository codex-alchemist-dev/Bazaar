using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Shrink-only guard (weekly audit 2026-12-07, W5; docs/design/16 "Bounded host commands"): a production source file that starts a child process
/// and waits for it (<c>WaitForExit</c>, <c>WaitForExitAsync</c>) must bound the wait: go through <c>BoundedProcess.RunAsync</c>
/// (<c>Bazaar.Server.Modules.Abstractions</c>), or show its own limit in the same file (<c>CancelAfter</c>, a timed <c>WaitAsync</c> or a
/// timed <c>WaitForExit</c>, or a source built from a timeout: <c>new CancellationTokenSource(timeout)</c>). A child that never exits would otherwise hold its caller forever. Files that still wait without a limit are
/// listed in <c>unbounded-process-wait-baseline.txt</c>; the list only shrinks (target zero): a new file fails, and a file that now bounds
/// its wait must leave the list. Test projects are not scanned. The check is per file, not per call: it is a tripwire, not a proof.
/// </summary>
public sealed class NoUnboundedProcessWaitTests
{
    private const string _baseline = "tests/Bazaar.Architecture.Tests/unbounded-process-wait-baseline.txt";

    private static readonly Regex _starts = new(@"\bProcess\s*\.\s*Start\s*\(|\bnew\s+Process\s*[({]|\bprocess\.Start\s*\(\s*\)", RegexOptions.CultureInvariant);

    private static readonly Regex _waits = new(@"\.\s*WaitForExit(Async)?\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex _bounded = new(
        @"CancelAfter\s*\(|new\s+CancellationTokenSource\s*\(\s*[\w.]*(Timeout|Limit|Grace|Delay)|BoundedProcess\s*\.\s*RunAsync|\.WaitAsync\s*\(\s*(?!(ct|token|cancellationToken|stoppingToken)\s*\))\w*[A-Za-z_.]*(Timeout|Grace|TimeSpan|Seconds|Delay)|\.WaitForExit\s*\(\s*[^)\s]",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Repo-relative paths (forward slashes) of files that start a process and wait on it with no limit in sight.</summary>
    internal static IEnumerable<string> Offenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => _starts.IsMatch(s.Text) && _waits.IsMatch(s.Text) && !_bounded.IsMatch(s.Text))
            .Select(s => s.Path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> Current() =>
        Offenders(ArchitectureRules.SourceFiles([Path.Combine(RepoPaths.Root, "src")]));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baseline))
            .Select(l => l.Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void No_new_unbounded_process_wait() =>
        Assert.Empty(Current().Where(o => !Baseline().Contains(o)).ToArray());

    [Fact]
    public void Unbounded_process_wait_baseline_has_no_stale_entries()
    {
        var current = Current().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from unbounded-process-wait-baseline.txt (they now bound the wait or no longer wait):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void The_five_runners_of_the_audit_use_the_shared_bounded_runner()
    {
        var current = Current().ToHashSet(StringComparer.Ordinal);
        string[] fixedByW5 =
        [
            "src/Bazaar.Server.Vms.HyperV/PowerShell/ProcessHyperVCommandRunner.cs",
            "src/Bazaar.Server.Vms.WindowsSandbox/WsbCli/ProcessWsbCommandRunner.cs",
            "src/Bazaar.Server.Vms.WindowsSandbox/ProcessHcsDiagRunner.cs",
            "src/Bazaar.Server.VmMounts.Providers/Smb/HostCommandRunner.cs",
            "src/Bazaar.Server.SealedGit/GitCommand.cs",
        ];
        foreach (var path in fixedByW5)
        {
            Assert.True(File.Exists(Path.Combine(RepoPaths.Root, path)), path);
            Assert.DoesNotContain(path, current);
            Assert.Contains("BoundedProcess.RunAsync", File.ReadAllText(Path.Combine(RepoPaths.Root, path)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Predicate_flags_an_unbounded_wait_and_passes_a_bounded_one()
    {
        const string unbounded = "var p = Process.Start(info); await p.WaitForExitAsync(ct);";
        const string cancelAfter = "var p = Process.Start(info); cts.CancelAfter(timeout); await p.WaitForExitAsync(cts.Token);";
        const string timedWait = "var p = Process.Start(info); await p.WaitForExitAsync().WaitAsync(_timeout);";
        const string shared = "var p = Process.Start(info); await BoundedProcess.RunAsync(p, limits, ct);";
        const string noWait = "var p = Process.Start(info); return p;";
        const string ctOnly = "var p = Process.Start(info); await p.WaitForExitAsync().WaitAsync(ct);";
        const string timedSource = "var p = Process.Start(info); using var t = new CancellationTokenSource(timeout); await p.WaitForExitAsync(t.Token);";

        Assert.Equal(["src/A.cs", "src/F.cs"], Offenders([
            ("src/A.cs", unbounded),
            ("src/B.cs", cancelAfter),
            ("src/C.cs", timedWait),
            ("src/D.cs", shared),
            ("src/E.cs", noWait),
            ("src/F.cs", ctOnly),
            ("src/G.cs", timedSource),
        ]).ToArray());
    }
}
