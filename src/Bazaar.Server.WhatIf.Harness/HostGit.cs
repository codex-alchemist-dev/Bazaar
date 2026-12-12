using System.Diagnostics;

namespace Bazaar.Server.WhatIf.Harness;

/// <summary>The one host-side git command the harness needs. A seam so a test can answer without a git program.</summary>
internal interface IHostGit
{
    /// <summary>Writes <c>git bundle create --all</c> of the repository to <paramref name="bundlePath"/>. False when git failed or timed out.</summary>
    Task<bool> BundleAsync(string repositoryPath, string bundlePath, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Runs the host's <c>git</c> program with no prompt, no hooks and no pager. Output is discarded.</summary>
internal sealed class ProcessHostGit : IHostGit
{
    public async Task<bool> BundleAsync(string repositoryPath, string bundlePath, TimeSpan timeout, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-C", repositoryPath, "-c", "core.hooksPath=/dev/null", "bundle", "create", bundlePath, "--all" })
            start.ArgumentList.Add(arg);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        // Drain both pipes so a full buffer cannot stall git.
        var drain = Task.WhenAll(process.StandardOutput.ReadToEndAsync(CancellationToken.None), process.StandardError.ReadToEndAsync(CancellationToken.None));
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await drain.ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            ct.ThrowIfCancellationRequested();
            return false;
        }
    }
}
