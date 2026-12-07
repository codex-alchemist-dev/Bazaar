using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.SealedGit.Tests;

/// <summary>git runs through the bounded runner: a hung or flooding git is killed and returned as a failure, never as a success or a cut listing.</summary>
public sealed class GitCommandLimitsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gitlimits").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string FakeGit(string body)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake git is a shell script.");
        var path = Path.Combine(_root, "fakegit-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    [Fact]
    public async Task A_hung_git_is_killed_at_the_limit_and_reported_as_timed_out()
    {
        var git = FakeGit("sleep 60");
        var watch = Stopwatch.StartNew();

        var result = await GitCommand.RunAsync(Path.Combine(_root, "repo.git"), ["status"], gitPath: git, limits: new BoundedProcessOptions(TimeSpan.FromMilliseconds(500), 1024), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.NotEqual(0, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_git_that_floods_output_is_killed_and_flagged_so_a_parser_never_sees_a_cut_listing()
    {
        var git = FakeGit("yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

        var result = await GitCommand.RunAsync(Path.Combine(_root, "repo.git"), ["ls-tree"], gitPath: git, limits: new BoundedProcessOptions(TimeSpan.FromSeconds(60), 4096), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.OutputExceeded);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public async Task A_cancelled_git_still_throws_cancellation_and_a_normal_git_returns_its_output()
    {
        var hung = FakeGit("sleep 60");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitCommand.RunAsync(Path.Combine(_root, "repo.git"), ["status"], gitPath: hung, cancellationToken: cts.Token));

        var ok = FakeGit("echo fine; exit 0");
        var result = await GitCommand.RunAsync(Path.Combine(_root, "repo.git"), ["status"], gitPath: ok, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal((0, "fine"), (result.ExitCode, result.StandardOutput.Trim()));
        Assert.False(result.TimedOut);
    }

    [Fact]
    public void The_shipped_limits_are_finite_and_the_options_carry_them()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), GitCommand.DefaultLimits.Validated().Timeout);
        var options = new SealedGitOptions();
        Assert.Equal(GitCommand.DefaultLimits.Timeout, options.CommandTimeout);
        Assert.Equal(GitCommand.DefaultLimits.MaxOutputChars, options.CommandOutputMaxChars);
    }
}
