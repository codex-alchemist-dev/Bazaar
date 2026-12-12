using Bazaar.Host.Database;
using Bazaar.Server.Providers.Fakes;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Providers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

public sealed class StartupSequenceTests
{
    private sealed class FakeLock(bool acquire) : IInstanceLock
    {
        public bool IsHeld { get; private set; }

        public bool Disposed { get; private set; }

        public Task<bool> TryAcquireAsync(CancellationToken ct)
        {
            IsHeld = acquire;
            return Task.FromResult(acquire);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            IsHeld = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeGate(Exception? failure = null) : ISchemaGate
    {
        public int Calls { get; private set; }

        public Task EnsureCurrentAsync(CancellationToken ct)
        {
            Calls++;
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public bool Stopped { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopped = true;
    }

    private static (StartupSequence Sequence, HostState State, HostExitCode Exit, FakeLifetime Lifetime) Create(
        FakeLock instanceLock, ISchemaGate gate, ProviderRole[]? required = null, IDataVolumeGuard[]? guards = null, IKekCustodyCheck? custody = null)
    {
        var state = new HostState(TimeProvider.System);
        var exit = new HostExitCode();
        var lifetime = new FakeLifetime();
        var options = Options.Create(new BazaarReadinessOptions { RequiredRoles = [.. required ?? []] });
        var report = new ProviderCapabilityReport([]);
        return (new StartupSequence(instanceLock, gate, report, options, state, exit, lifetime, NullLogger<StartupSequence>.Instance, guards, custody), state, exit, lifetime);
    }

    private sealed class FakeGuard(DataVolumeRefusedException? refusal = null) : IDataVolumeGuard
    {
        public int Calls { get; private set; }

        public ValueTask<DataVolumeVerification> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return refusal is null ? ValueTask.FromResult<DataVolumeVerification>(null!) : ValueTask.FromException<DataVolumeVerification>(refusal);
        }

        public void EnsureInsideDataRoot(IEnumerable<string> paths)
        {
        }
    }

    [Fact]
    public async Task A_refused_data_volume_stops_the_host_with_exit_code_78_before_the_lock_is_taken()
    {
        var gate = new FakeGate();
        var instanceLock = new FakeLock(acquire: true);
        var guard = new FakeGuard(new DataVolumeRefusedException(DataVolumeRefusal.NotEncrypted, "plain folder"));
        var (sequence, state, exit, lifetime) = Create(instanceLock, gate, guards: [guard]);

        await sequence.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(lifetime.Stopped);
        Assert.Equal(78, exit.Value);
        Assert.False(instanceLock.IsHeld);
        Assert.Equal(0, gate.Calls);
        Assert.False(state.Started);
    }

    [Fact]
    public async Task A_verified_data_volume_lets_the_start_continue()
    {
        var gate = new FakeGate();
        var guard = new FakeGuard();
        var (sequence, state, exit, lifetime) = Create(new FakeLock(acquire: true), gate, guards: [guard]);

        await sequence.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, guard.Calls);
        Assert.True(state.Started);
        Assert.Equal(0, exit.Value);
        Assert.False(lifetime.Stopped);
    }

    private sealed class FakeCustody(KekCustodyResult result) : IKekCustodyCheck
    {
        public int Calls { get; private set; }

        public Task<KekCustodyResult> CheckAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    // Chaos finding: a host started against an unmounted data root minted a new key file, ran, and failed every encrypted
    // read and write while reporting ready.
    [Fact]
    public async Task A_key_file_that_opens_none_of_the_stored_keys_refuses_the_start()
    {
        var custody = new FakeCustody(new KekCustodyResult(Stored: 12, Opened: 0));
        var (sequence, state, exit, lifetime) = Create(new FakeLock(acquire: true), new FakeGate(), custody: custody);

        await sequence.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, exit.Value);
        Assert.True(lifetime.Stopped);
        Assert.False(state.Started);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public async Task A_first_start_or_a_matching_key_file_starts(int stored, int opened)
    {
        var custody = new FakeCustody(new KekCustodyResult(stored, opened));
        var (sequence, state, exit, _) = Create(new FakeLock(acquire: true), new FakeGate(), custody: custody);

        await sequence.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, custody.Calls);
        Assert.True(state.Started);
        Assert.Equal(0, exit.Value);
    }

    [Fact]
    public async Task The_key_check_does_not_run_when_the_schema_is_refused()
    {
        var custody = new FakeCustody(new KekCustodyResult(0, 0));
        var (sequence, _, _, _) = Create(new FakeLock(acquire: true), new FakeGate(new InvalidOperationException("newer")), custody: custody);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0, custody.Calls);
    }

    [Fact]
    public async Task Second_instance_stops_the_host_with_exit_code_1_and_skips_the_rest()
    {
        var gate = new FakeGate();
        var (sequence, state, exit, lifetime) = Create(new FakeLock(acquire: false), gate);

        await Assert.ThrowsAsync<StartupRefusedException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.True(lifetime.Stopped);
        Assert.Equal(1, exit.Value);
        Assert.Equal(0, gate.Calls);
        Assert.False(state.Started);
    }

    [Fact]
    public async Task Successful_start_marks_started_after_the_schema_check()
    {
        var gate = new FakeGate();
        var (sequence, state, exit, lifetime) = Create(new FakeLock(acquire: true), gate);

        await sequence.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(state.Started);
        Assert.Equal(1, gate.Calls);
        Assert.Equal(0, exit.Value);
        Assert.False(lifetime.Stopped);
    }

    [Fact]
    public async Task Schema_mismatch_fails_the_start_and_never_marks_ready()
    {
        var (sequence, state, _, _) = Create(new FakeLock(acquire: true), new FakeGate(new InvalidOperationException("schema newer")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.False(state.Started);
    }

    [Fact]
    public async Task A_schema_refusal_is_a_clean_refusal_with_exit_code_1()
    {
        // Chaos finding A4: a schema refusal used to escape StartAsync unguarded and end the process as a crash.
        var (sequence, state, exit, lifetime) = Create(new FakeLock(acquire: true), new FakeGate(new Cdax.Database.MigrationException("schema is newer than this build")));

        var refusal = await Assert.ThrowsAsync<StartupRefusedException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal("schema is newer than this build", refusal.Message);
        Assert.Equal(1, exit.Value);
        Assert.True(lifetime.Stopped);
        Assert.False(state.Started);
    }

    [Fact]
    public async Task An_unreachable_database_is_a_clean_refusal_without_leaking_details()
    {
        var failure = new Npgsql.NpgsqlException("Host=db;Password=hunter2 refused");
        var (sequence, _, exit, _) = Create(new FakeLock(acquire: true), new FakeGate(failure));

        var refusal = await Assert.ThrowsAsync<StartupRefusedException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.DoesNotContain("hunter2", refusal.Message);
        Assert.Equal(1, exit.Value);
    }

    [Fact]
    public async Task Missing_required_provider_role_refuses_to_start()
    {
        var (sequence, state, _, _) = Create(new FakeLock(acquire: true), new FakeGate(), [ProviderRole.Cache]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sequence.StartAsync(TestContext.Current.CancellationToken));

        Assert.False(state.Started);
    }

    [Fact]
    public async Task Stop_releases_the_lock()
    {
        var instanceLock = new FakeLock(acquire: true);
        var (sequence, _, _, _) = Create(instanceLock, new FakeGate());

        await sequence.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(instanceLock.Disposed);
    }

    /// <summary>Captures what the startup sequence logs, so the provider and service-manager states can be asserted by level and text.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static (StartupSequence Sequence, CapturingLogger<StartupSequence> Log) CreateWithProviders(IServiceHostProvider[] serviceHosts)
    {
        var state = new HostState(TimeProvider.System);
        var log = new CapturingLogger<StartupSequence>();
        var options = Options.Create(new BazaarReadinessOptions { RequiredRoles = [] });
        var report = new ProviderCapabilityReport(serviceHosts);
        var sequence = new StartupSequence(new FakeLock(acquire: true), new FakeGate(), report, options, state, new HostExitCode(), new FakeLifetime(), log);
        return (sequence, log);
    }

    [Fact]
    public async Task A_service_host_that_is_not_usable_is_one_warning_that_names_the_reason()
    {
        var (sequence, log) = CreateWithProviders([new FakeServiceHostProvider("systemd", usable: false, reason: "systemd is not running")]);

        await sequence.StartAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("systemd", StringComparison.Ordinal) && e.Message.Contains("systemd is not running", StringComparison.Ordinal));
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("runs unsupervised", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("service_host", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_usable_service_host_logs_no_service_manager_warning()
    {
        var (sequence, log) = CreateWithProviders([new FakeServiceHostProvider("systemd", usable: true)]);

        await sequence.StartAsync(CancellationToken.None);

        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("service_host: systemd usable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_with_no_service_host_provider_at_all_warns_that_it_runs_unsupervised()
    {
        var (sequence, log) = CreateWithProviders([]);

        await sequence.StartAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("runs unsupervised", StringComparison.Ordinal));
    }
}
