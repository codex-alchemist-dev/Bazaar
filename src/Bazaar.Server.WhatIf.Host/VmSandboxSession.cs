using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// One sandbox VM for one branch. Tasks go to <see cref="ISandboxHarness"/>; collection runs the CI command and a diff count in the guest and asks
/// the harness for the review band. Teardown retires the VM, is safe to call twice, and never reports host text to the run record.
/// </summary>
internal sealed class VmSandboxSession(
    Guid vmId,
    string sessionId,
    Guid sandboxId,
    SandboxVmSpec spec,
    IGuestChannel channel,
    string baseCommit,
    ISandboxVmProvisioner vms,
    ISandboxHarness harness,
    SandboxSessionRegistry registry,
    WhatIfHostSettings settings) : ISandboxSession
{
    private long _tokens;
    private int _tornDown;

    public string SessionId => sessionId;

    public async Task<SandboxTaskResult> RunTaskAsync(string task, CancellationToken ct = default)
    {
        var result = await harness.RunTaskAsync(Request(task), ct).ConfigureAwait(false);
        Interlocked.Add(ref _tokens, Math.Max(0, result.Tokens));
        return new SandboxTaskResult(result.Completed, result.Completed ? null : result.FailureCode);
    }

    public async Task<BranchMeasurement> CollectAsync(CancellationToken ct = default)
    {
        var ci = await GuestCommands.RunAsync(channel, settings.RepoPath, settings.CiCommand, settings.CiTimeout, settings.MaxOutputChars, ct).ConfigureAwait(false);

        // Stage everything so new files count, then count lines against the commit the session started from.
        await RequireAsync(["git", "add", "-A"], ct).ConfigureAwait(false);
        var numstat = await RequireAsync(["git", "diff", "--cached", "--numstat", baseCommit], ct).ConfigureAwait(false);

        var review = await harness.ReviewAsync(Request(string.Empty), ct).ConfigureAwait(false);
        var tokens = Interlocked.Add(ref _tokens, Math.Max(0, review.Tokens));
        return new BranchMeasurement(ci.Succeeded, CountLines(numstat.Stdout), review.Band, tokens);
    }

    public async Task TeardownAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _tornDown, 1) == 1)
            return;
        registry.Remove(sessionId);
        await vms.RetireAsync(vmId, ct).ConfigureAwait(false);
    }

    internal static int CountLines(string numstat)
    {
        long total = 0;
        foreach (var line in numstat.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            // A binary file reports "-" for both counts and adds no lines.
            if (parts.Length >= 2 && long.TryParse(parts[0], out var added) && long.TryParse(parts[1], out var deleted))
                total += added + deleted;
        }

        return (int)Math.Min(int.MaxValue, total);
    }

    private SandboxHarnessRequest Request(string task) => new(spec.RunId, spec.Branch, sandboxId, task);

    private async Task<GuestCommands.Output> RequireAsync(string[] argv, CancellationToken ct)
    {
        var output = await GuestCommands.RunAsync(channel, settings.RepoPath, argv, settings.GitTimeout, settings.MaxOutputChars, ct).ConfigureAwait(false);
        if (!output.Succeeded)
            throw new InvalidOperationException("A git command failed in the sandbox guest.");
        return output;
    }
}
