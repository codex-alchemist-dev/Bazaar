using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Tests;

/// <summary>The <c>pg_checksums</c> verifier runs through the bounded runner: a run past its limit or output cap is a failure, never a pass (docs/design/16).</summary>
public sealed class PgChecksumsLimitsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-pgc-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_check_past_its_time_limit_is_a_failure_and_never_a_pass()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake pg_checksums is a shell script.");
        var bundle = InstallFakeTool("sleep 60");
        var verifier = new PgChecksumsProcessVerifier(bundle, new BoundedProcessOptions(TimeSpan.FromSeconds(1), 4096));
        var watch = Stopwatch.StartNew();

        var result = await verifier.CheckAsync(ClusterDirectory(), Ct);

        Assert.Equal(PostgresChecksumOutcome.Failed, result.Outcome);
        Assert.Contains("limit", result.Detail, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_check_that_writes_past_the_output_cap_is_a_failure_and_never_a_pass()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake pg_checksums is a shell script.");
        var bundle = InstallFakeTool("head -c 200000 /dev/zero | tr '\0' a; exit 0");
        var verifier = new PgChecksumsProcessVerifier(bundle, new BoundedProcessOptions(TimeSpan.FromMinutes(1), 1000));

        var result = await verifier.CheckAsync(ClusterDirectory(), Ct);

        Assert.Equal(PostgresChecksumOutcome.Failed, result.Outcome);
        Assert.Contains("more output", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quick_clean_check_still_passes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake pg_checksums is a shell script.");
        var bundle = InstallFakeTool("exit 0");
        var verifier = new PgChecksumsProcessVerifier(bundle, new BoundedProcessOptions(TimeSpan.FromMinutes(1), 4096));

        Assert.Equal(PostgresChecksumOutcome.Passed, (await verifier.CheckAsync(ClusterDirectory(), Ct)).Outcome);
    }

    /// <summary>A bundle with <c>16/bin/pg_checksums</c>, a shell script that runs <paramref name="body"/>.</summary>
    private string InstallFakeTool(string body)
    {
        var bin = Path.Combine(_root, "bundle", "16", "bin");
        Directory.CreateDirectory(bin);
        var tool = Path.Combine(bin, "pg_checksums");
        File.WriteAllText(tool, "#!/bin/sh\n" + body + "\n");
#pragma warning disable CA1416 // Only reached on non-Windows hosts (each test skips on Windows).
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        return Path.Combine(_root, "bundle");
    }

    private string ClusterDirectory()
    {
        var cluster = Path.Combine(_root, "cluster");
        Directory.CreateDirectory(cluster);
        File.WriteAllText(Path.Combine(cluster, "PG_VERSION"), "16\n");
        return cluster;
    }
}
