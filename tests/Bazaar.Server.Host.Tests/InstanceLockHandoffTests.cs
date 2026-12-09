using Bazaar.Host.Database;
using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Host.Tests;

public sealed class InstanceLockHandoffTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("handoff").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class ScriptedLock(int refusals) : IInstanceLock
    {
        private int _calls;

        public int Calls => _calls;

        public bool IsHeld { get; private set; }

        public Task<bool> TryAcquireAsync(CancellationToken ct)
        {
            IsHeld = Interlocked.Increment(ref _calls) > refusals;
            return Task.FromResult(IsHeld);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }

    [Fact]
    public async Task A_free_lock_is_taken_at_once_even_with_a_wait()
    {
        var instanceLock = new ScriptedLock(0);
        Assert.True(await InstanceLockHandoff.AcquireAsync(instanceLock, TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.Equal(1, instanceLock.Calls);
    }

    [Fact]
    public async Task A_held_lock_is_refused_at_once_without_a_wait()
    {
        var instanceLock = new ScriptedLock(int.MaxValue);
        Assert.False(await InstanceLockHandoff.AcquireAsync(instanceLock, TimeSpan.Zero, TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.Equal(1, instanceLock.Calls);
    }

    [Fact]
    public async Task A_held_lock_is_retried_until_the_old_instance_lets_go()
    {
        var instanceLock = new ScriptedLock(3);
        Assert.True(await InstanceLockHandoff.AcquireAsync(instanceLock, TimeSpan.FromSeconds(10), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.Equal(4, instanceLock.Calls);
    }

    [Fact]
    public async Task A_lock_that_stays_held_past_the_wait_is_refused()
    {
        var instanceLock = new ScriptedLock(int.MaxValue);
        Assert.False(await InstanceLockHandoff.AcquireAsync(instanceLock, TimeSpan.FromMilliseconds(600), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.True(instanceLock.Calls >= 2);
    }

    [Fact]
    public void Settings_are_read_from_the_environment_and_the_wait_is_capped()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InstanceLockHandoff.WaitVariable] = "99999",
            [InstanceLockHandoff.DirectoryVariable] = _dir,
            [InstanceLockHandoff.SlotVariable] = "slot-a",
        }).Build();

        var handoff = InstanceLockHandoff.FromConfiguration(config);

        Assert.Equal(TimeSpan.FromSeconds(InstanceLockHandoff.MaxWaitSeconds), handoff.Wait);
        Assert.Equal(_dir, handoff.Directory);
        Assert.Equal("slot-a", handoff.Slot);
        Assert.Equal(TimeSpan.Zero, InstanceLockHandoff.FromConfiguration(new ConfigurationBuilder().Build()).Wait);
    }

    private string WriteRequest(string json)
    {
        var path = Path.Combine(_dir, InstanceLockHandoff.RequestFileName);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Only_a_new_request_for_this_slot_is_obeyed()
    {
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        var path = WriteRequest("{\"slot\":\"slot-b\"}");

        Assert.True(InstanceLockHandoff.IsRequestForThisProcess(path, "slot-b", before));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(path, "slot-a", before));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(path, null, before));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(path, "slot-b", DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(WriteRequest("not json"), "slot-b", before));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(WriteRequest("{\"slot\":" + 1 + "}"), "slot-b", before));
        Assert.False(InstanceLockHandoff.IsRequestForThisProcess(Path.Combine(_dir, "missing.json"), "slot-b", before));
    }

    [Fact]
    public async Task The_watcher_stops_the_host_with_exit_code_zero_on_a_request_for_its_slot()
    {
        var exit = new HostExitCode { Value = 7 };
        using var lifetime = new Lifetime();
        var state = new HostState(TimeProvider.System);
        var watcher = new HandoffRequestWatcher(new InstanceLockHandoff(TimeSpan.Zero, _dir, "slot-b"), state, exit, lifetime, TimeProvider.System, NullLogger<HandoffRequestWatcher>.Instance);
        await watcher.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);

        WriteRequest("{\"slot\":\"slot-a\"}");
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);

        WriteRequest("{\"slot\":\"slot-b\"}");
        SpinWait.SpinUntil(() => lifetime.ApplicationStopping.IsCancellationRequested, TimeSpan.FromSeconds(5));
        await watcher.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(lifetime.ApplicationStopping.IsCancellationRequested);
        Assert.Equal(0, exit.Value);
    }
}
