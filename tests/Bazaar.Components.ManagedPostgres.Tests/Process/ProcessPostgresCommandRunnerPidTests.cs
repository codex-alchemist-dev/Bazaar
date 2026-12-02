using System.Diagnostics;

namespace Bazaar.Components.ManagedPostgres.Tests;

public sealed class ProcessPostgresCommandRunnerPidTests
{
    [Theory]
    [InlineData("postgres", true)]
    [InlineData("postgres.exe", true)]
    [InlineData("Postgres.EXE", true)]
    [InlineData("postmaster", true)]
    [InlineData("postgres-helper", false)]
    [InlineData("bash", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsPostgresName_accepts_only_server_process_names(string? name, bool expected) =>
        Assert.Equal(expected, ProcessPostgresCommandRunner.IsPostgresName(name));

    [Fact]
    public void A_live_pid_that_is_not_postgres_is_not_alive()
    {
        // The test host's own pid is live, but it is not a postgres: a recycled pid must read as gone.
        var runner = new ProcessPostgresCommandRunner();

        Assert.False(runner.IsProcessAlive(Environment.ProcessId));
        Assert.True(runner.Attach(Environment.ProcessId).HasExited);
    }

    [Fact]
    public void A_live_pid_named_postgres_is_alive()
    {
        var runner = new ProcessPostgresCommandRunner(_ => "postgres");

        Assert.True(runner.IsProcessAlive(Environment.ProcessId));
        Assert.False(runner.Attach(Environment.ProcessId).HasExited);
    }

    [Fact]
    public async Task Attached_kill_never_signals_a_process_that_is_not_postgres()
    {
        using var bystander = StartSleeper();
        var runner = new ProcessPostgresCommandRunner(pid => pid == bystander.Id ? "sleep" : null);

        runner.Attach(bystander.Id).Kill();
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.False(bystander.HasExited);
        bystander.Kill();
    }

    [Fact]
    public async Task Attached_kill_stops_a_process_verified_as_postgres()
    {
        using var target = StartSleeper();
        var runner = new ProcessPostgresCommandRunner(pid => pid == target.Id ? "postgres" : null);

        runner.Attach(target.Id).Kill();
        await target.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(target.HasExited);
    }

    private static Process StartSleeper()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            : new ProcessStartInfo("sleep", "60");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        return Process.Start(info)!;
    }
}
