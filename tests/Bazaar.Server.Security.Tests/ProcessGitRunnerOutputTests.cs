using Bazaar.Server.Security.Audit.Anchors;

namespace Bazaar.Server.Security.Tests;

/// <summary>The anchor git runner is bounded (weekly audit 2026-12-14, W7): git that floods output is killed, and the caller gets a failure with no text.</summary>
public sealed class ProcessGitRunnerOutputTests
{
    [Fact]
    public async Task A_git_that_floods_output_is_killed_and_returns_a_failure_with_no_text()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The alias runs a shell command.");
        var dir = Directory.CreateTempSubdirectory("gitflood").FullName;
        try
        {
            // git runs a shell alias that never stops writing; the default cap (4 Mi per stream) cuts it and kills the tree.
            var result = await new ProcessGitRunner().RunAsync(
                dir,
                ["-c", "alias.flood=!yes flood-flood-flood-flood", "flood"],
                TestContext.Current.CancellationToken);

            Assert.Equal(-1, result.ExitCode);
            Assert.Equal(string.Empty, result.StandardOutput);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
