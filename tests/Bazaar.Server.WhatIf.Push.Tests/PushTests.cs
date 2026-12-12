using System.Diagnostics;
using Bazaar.Server.Git;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.WhatIf.Push.Tests;

public sealed class PushTests : IDisposable
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly string[] _identity = ["-c", "user.name=t", "-c", "user.email=t@invalid", "-c", "init.defaultBranch=main", "-c", "commit.gpgsign=false"];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-push-test-" + Guid.NewGuid().ToString("N"));

    public PushTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Git(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in _identity.Concat(args))
            start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}");
        return output.Trim();
    }

    /// <summary>A transport that does what the real one does, with the git program: fetch the remote, push one branch.</summary>
    private sealed class CliTransport : IGitRemoteTransport
    {
        public List<string> Pushed { get; } = [];

        public Task FetchAsync(string repoPath, CancellationToken cancellationToken)
        {
            Git(repoPath, "fetch", "--quiet", "origin", "+refs/heads/*:refs/remotes/origin/*");
            return Task.CompletedTask;
        }

        public Task PushAsync(string checkoutPath, string branch, CancellationToken cancellationToken)
        {
            Assert.Equal(branch, Git(checkoutPath, "rev-parse", "--abbrev-ref", "HEAD"));
            Git(checkoutPath, "push", "--quiet", "origin", $"refs/heads/{branch}:refs/heads/{branch}");
            Pushed.Add(branch);
            return Task.CompletedTask;
        }
    }

    private (string Remote, string BundlePath, string Base, string Tip) Scenario()
    {
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        Git(source, "init", "--quiet");
        File.WriteAllText(Path.Combine(source, "a.txt"), "one\n");
        Git(source, "add", "-A");
        Git(source, "commit", "--quiet", "-m", "base");
        var baseCommit = Git(source, "rev-parse", "HEAD");

        var remote = Path.Combine(_root, "remote.git");
        Git(_root, "clone", "--quiet", "--bare", source, remote);

        // The guest: a clone with one more commit, bundled the way the push gate does it.
        var guest = Path.Combine(_root, "guest");
        Git(_root, "clone", "--quiet", source, guest);
        File.WriteAllText(Path.Combine(guest, "b.txt"), "two\n");
        Git(guest, "add", "-A");
        Git(guest, "commit", "--quiet", "-m", "sandbox work");
        var tip = Git(guest, "rev-parse", "HEAD");
        var bundle = Path.Combine(_root, "work.bundle");
        Git(guest, "bundle", "create", bundle, "HEAD", "^" + baseCommit);
        return (remote, bundle, baseCommit, tip);
    }

    private BundleRefPusher Pusher(string remote, CliTransport? transport, Func<WhatIfPushSettings, WhatIfPushSettings>? tweak = null)
    {
        var settings = new WhatIfPushSettings { CheckoutPath = Path.Combine(_root, "push-checkout"), RemoteUrl = remote, Provider = "github", Repository = "owner/name" };
        return new BundleRefPusher(tweak?.Invoke(settings) ?? settings, transport, new ProcessPushGit());
    }

    private static int TempBundles() => Directory.GetFiles(Path.GetTempPath(), "bazaar-whatif-push-*.bundle").Length;

    [Fact]
    public async Task A_bundle_is_verified_fetched_and_pushed_as_the_sandbox_ref_and_leaves_nothing_behind()
    {
        Assert.SkipUnless(GitAvailable(), "git is not available.");
        var (remote, bundlePath, _, tip) = Scenario();
        var transport = new CliTransport();
        var before = TempBundles();
        using var pusher = Pusher(remote, transport);

        await using var bundle = File.OpenRead(bundlePath);
        var pushed = await pusher.PushBundleAsync("sandbox/run-1/a", bundle, _ct);

        Assert.Equal("sandbox/run-1/a", pushed);
        Assert.Equal(["sandbox/run-1/a"], transport.Pushed);
        Assert.Equal(tip, Git(remote, "rev-parse", "refs/heads/sandbox/run-1/a"));
        // The default branch of the remote is untouched.
        Assert.NotEqual(tip, Git(remote, "rev-parse", "refs/heads/main"));
        // The checkout holds no sandbox branch afterwards, and the marker the transport reads names the configured repository.
        var checkout = Path.Combine(_root, "push-checkout");
        Assert.Equal(string.Empty, Git(checkout, "branch", "--list", "sandbox/*"));
        Assert.Equal(["github", "owner/name"], File.ReadAllLines(Path.Combine(checkout, ".git", "bazaar-repo")));
        Assert.Equal(before, TempBundles());
    }

    [Fact]
    public async Task A_second_push_reuses_the_checkout()
    {
        Assert.SkipUnless(GitAvailable(), "git is not available.");
        var (remote, bundlePath, _, tip) = Scenario();
        var transport = new CliTransport();
        using var pusher = Pusher(remote, transport);

        await using (var one = File.OpenRead(bundlePath))
            await pusher.PushBundleAsync("sandbox/r/one", one, _ct);
        await using (var two = File.OpenRead(bundlePath))
            await pusher.PushBundleAsync("sandbox/r/two", two, _ct);

        Assert.Equal(tip, Git(remote, "rev-parse", "refs/heads/sandbox/r/one"));
        Assert.Equal(tip, Git(remote, "rev-parse", "refs/heads/sandbox/r/two"));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("agent/x")]
    [InlineData("sandbox/../main")]
    [InlineData("sandbox/")]
    public async Task A_ref_outside_sandbox_is_refused_before_anything_is_written(string sandboxRef)
    {
        var transport = new CliTransport();
        using var pusher = Pusher(Path.Combine(_root, "none.git"), transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pusher.PushBundleAsync(sandboxRef, new MemoryStream([1]), _ct));

        Assert.Empty(transport.Pushed);
        Assert.False(Directory.Exists(Path.Combine(_root, "push-checkout")));
    }

    [Fact]
    public async Task A_bundle_that_is_not_a_bundle_pushes_nothing()
    {
        Assert.SkipUnless(GitAvailable(), "git is not available.");
        var (remote, _, _, _) = Scenario();
        var transport = new CliTransport();
        var before = TempBundles();
        using var pusher = Pusher(remote, transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pusher.PushBundleAsync("sandbox/r/bad", new MemoryStream("not a bundle"u8.ToArray()), _ct));

        Assert.Empty(transport.Pushed);
        Assert.Equal(string.Empty, Git(remote, "branch", "--list", "sandbox/*"));
        Assert.Equal(before, TempBundles());
    }

    [Fact]
    public async Task Incomplete_settings_or_no_transport_push_nothing()
    {
        using var noSettings = Pusher("", new CliTransport(), s => s with { RemoteUrl = "" });
        using var noRepository = Pusher("x", new CliTransport(), s => s with { Repository = "name-only" });
        using var noTransport = Pusher("x", null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => noSettings.PushBundleAsync("sandbox/r/a", new MemoryStream([1]), _ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => noRepository.PushBundleAsync("sandbox/r/a", new MemoryStream([1]), _ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => noTransport.PushBundleAsync("sandbox/r/a", new MemoryStream([1]), _ct));
    }

    [Fact]
    public void Settings_read_the_section()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WhatIf:Push:CheckoutPath"] = "/data/push",
            ["Bazaar:WhatIf:Push:RemoteUrl"] = "https://example.invalid/o/n.git",
            ["Bazaar:WhatIf:Push:Repository"] = "o/n",
            ["Bazaar:WhatIf:Push:GitTimeout"] = "bad",
        }).Build();

        var s = WhatIfPushSettings.From(configuration);

        Assert.True(s.IsComplete);
        Assert.Equal("github", s.Provider);
        Assert.Equal(TimeSpan.FromMinutes(5), s.GitTimeout);
    }

    private static bool GitAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, UseShellExecute = false });
            p!.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
