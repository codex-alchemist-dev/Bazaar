using System.Diagnostics;
using Bazaar.Server.Setup;
using Cdax.Setup;

namespace Bazaar.Server.Tests.Setup;

/// <summary>The git fetcher's commands are bounded (weekly audit 2026-12-14, W7): a git that hangs is killed at the fetch's own timeout and the fetch fails.</summary>
public sealed class GitCliFetcherLimitsTests
{
    [Fact]
    public async Task A_hung_git_is_killed_at_the_timeout_and_the_fetch_fails_instead_of_waiting()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake git is a shell script.");
        var root = Directory.CreateTempSubdirectory("gitcli-limits").FullName;
        try
        {
            var fakeGit = Path.Combine(root, "fake-git");
            File.WriteAllText(fakeGit, "#!/bin/sh\nsleep 60\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fakeGit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var fetcher = new GitCliFetcher(new GitTemplateOptions { GitExecutable = fakeGit, Timeout = TimeSpan.FromSeconds(1) });
            var watch = Stopwatch.StartNew();

            var result = await fetcher.FetchAsync(
                new GitFetchRequest("https://example.test/r.git", new string('a', 40), Path.Combine(root, "dest")),
                TestContext.Current.CancellationToken);

            Assert.NotEqual(GitFetchStatus.Ok, result.Status);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
