using Bazaar.Host.Database;
using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Host.Tests;

/// <summary>Chaos finding A1 without a database: readiness and the watchdog act on the verified lock status, not on the connection object.</summary>
public sealed class InstanceLockWatchdogTests
{
    [Fact]
    public async Task Readiness_is_false_and_the_watchdog_keeps_running_while_the_database_is_unavailable()
    {
        var instanceLock = new FakeLock(InstanceLockStatus.DatabaseUnavailable);
        var ct = TestContext.Current.CancellationToken;
        Assert.False((await new InstanceLockReadinessCheck(instanceLock).CheckAsync(ct)).Ok);

        var state = new HostState(TimeProvider.System);
        var exit = new HostExitCode();
        var lifetime = new RecordingLifetime();
        var watchdog = new InstanceLockWatchdog(
            instanceLock, state, exit, lifetime, NullLogger<InstanceLockWatchdog>.Instance);

        Assert.True(await watchdog.CheckOnceAsync(ct));
        Assert.False(lifetime.Stopped);
        Assert.Equal(0, exit.Value);
    }

    [Fact]
    public async Task Watchdog_stops_the_host_when_the_lock_is_taken_by_another()
    {
        var instanceLock = new FakeLock(InstanceLockStatus.TakenByAnother);
        var state = new HostState(TimeProvider.System);
        var exit = new HostExitCode();
        var lifetime = new RecordingLifetime();
        var watchdog = new InstanceLockWatchdog(
            instanceLock, state, exit, lifetime, NullLogger<InstanceLockWatchdog>.Instance);

        Assert.False(await watchdog.CheckOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, exit.Value);
        Assert.True(lifetime.Stopped);
    }

    private sealed class FakeLock(InstanceLockStatus status) : IInstanceLock
    {
        public bool IsHeld => true; // the connection object looks fine; only the verification knows better

        public Task<bool> TryAcquireAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<InstanceLockStatus> VerifyAsync(CancellationToken ct) => Task.FromResult(status);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingLifetime : IHostApplicationLifetime
    {
        public bool Stopped { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopped = true;
    }
}
