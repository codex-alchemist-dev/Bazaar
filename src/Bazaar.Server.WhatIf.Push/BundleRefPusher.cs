using System.Diagnostics;
using Bazaar.Server.Git;

namespace Bazaar.Server.WhatIf.Push;

/// <summary>
/// <see cref="ISandboxRefPusher"/> for the host side of the What If push gate (docs/design/26 "What If production bindings", DECISIONS-LOG C05: tokens never
/// enter a VM). The bundle from the guest is verified and fetched, with object checks, into a dedicated host checkout, checked out as the sandbox ref, and
/// pushed through <see cref="IGitRemoteTransport"/>, which leases the host credential for that push only. It refuses anything outside <c>sandbox/</c>, never
/// pushes a default branch and opens no pull request. Pushes are serialised; the temporary bundle file is removed on every path.
/// </summary>
public sealed class BundleRefPusher : ISandboxRefPusher, IDisposable
{
    private const string _markerFile = "bazaar-repo";

    private readonly WhatIfPushSettings _settings;
    private readonly IGitRemoteTransport? _transport;
    private readonly IPushGit _git;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal BundleRefPusher(WhatIfPushSettings settings, IGitRemoteTransport? transport, IPushGit git)
    {
        _settings = settings;
        _transport = transport;
        _git = git;
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async Task<string> PushBundleAsync(string sandboxRef, Stream bundle, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (!SandboxRequestGuard.IsSandboxRef(sandboxRef))
            throw new InvalidOperationException("Only sandbox/ refs may be pushed.");
        if (!_settings.IsComplete)
            throw new InvalidOperationException("The push checkout and remote are not configured.");
        var transport = _transport ?? throw new InvalidOperationException("No git remote transport is registered.");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var temp = Path.Combine(Path.GetTempPath(), "bazaar-whatif-push-" + Guid.NewGuid().ToString("N") + ".bundle");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await bundle.CopyToAsync(file, ct).ConfigureAwait(false);

            var checkout = Path.GetFullPath(_settings.CheckoutPath);
            await EnsureCheckoutAsync(checkout, ct).ConfigureAwait(false);

            // The bundle is incremental: its prerequisites are on the remote, so bring them in first (this lease is for a read).
            await transport.FetchAsync(checkout, ct).ConfigureAwait(false);
            await RunAsync(checkout, ["bundle", "verify", temp], ct).ConfigureAwait(false);
            await RunAsync(checkout, ["-c", "fetch.fsckObjects=true", "-c", "transfer.fsckObjects=true", "fetch", "--no-tags", "--no-write-fetch-head", temp, "HEAD:refs/bazaar/whatif-incoming"], ct).ConfigureAwait(false);
            await RunAsync(checkout, ["checkout", "--quiet", "--force", "-B", sandboxRef, "refs/bazaar/whatif-incoming"], ct).ConfigureAwait(false);
            try
            {
                await transport.PushAsync(checkout, sandboxRef, ct).ConfigureAwait(false);
            }
            finally
            {
                // Leave no branch behind in the checkout; a failed cleanup does not hide the push result.
                await _git.RunAsync(checkout, ["checkout", "--quiet", "--detach"], _settings.GitTimeout, CancellationToken.None).ConfigureAwait(false);
                await _git.RunAsync(checkout, ["branch", "--quiet", "-D", sandboxRef], _settings.GitTimeout, CancellationToken.None).ConfigureAwait(false);
                await _git.RunAsync(checkout, ["update-ref", "-d", "refs/bazaar/whatif-incoming"], _settings.GitTimeout, CancellationToken.None).ConfigureAwait(false);
            }

            return sandboxRef;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }

            _gate.Release();
        }
    }

    private async Task EnsureCheckoutAsync(string checkout, CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(checkout, ".git")))
        {
            Directory.CreateDirectory(checkout);
            await RunAsync(checkout, ["init", "--quiet"], ct).ConfigureAwait(false);
        }

        if (!await _git.RunAsync(checkout, ["remote", "get-url", "origin"], _settings.GitTimeout, ct).ConfigureAwait(false))
            await RunAsync(checkout, ["remote", "add", "origin", _settings.RemoteUrl], ct).ConfigureAwait(false);

        // The transport reads the repository it leases a credential for from this marker (provider and full name); the checkout is the host's own.
        await File.WriteAllLinesAsync(Path.Combine(checkout, ".git", _markerFile), [_settings.Provider, _settings.Repository], ct).ConfigureAwait(false);
    }

    private async Task RunAsync(string checkout, string[] args, CancellationToken ct)
    {
        if (!await _git.RunAsync(checkout, args, _settings.GitTimeout, ct).ConfigureAwait(false))
            throw new InvalidOperationException("A host git command failed while pushing the sandbox ref.");
    }
}

/// <summary>Runs the host's <c>git</c> with the shape every push step shares. A seam so a test can answer without a git program.</summary>
internal interface IPushGit
{
    /// <summary>Runs <c>git -C &lt;checkout&gt; ...</c>. True on exit code 0.</summary>
    Task<bool> RunAsync(string checkout, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Runs <c>git</c> with no prompt, no hooks and no system config. Output is discarded.</summary>
internal sealed class ProcessPushGit : IPushGit
{
    public async Task<bool> RunAsync(string checkout, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        // -C goes first, then the hook-off setting, then the caller's arguments (which may carry their own -c settings).
        foreach (var arg in new[] { "-C", checkout, "-c", "core.hooksPath=/dev/null" })
            start.ArgumentList.Add(arg);
        foreach (var arg in args)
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
