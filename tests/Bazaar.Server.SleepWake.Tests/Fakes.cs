using Bazaar.Server.Providers;
using Bazaar.Server.Watchdog;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.SleepWake.Tests;

/// <summary>A controllable <see cref="ISleepable"/>. It records every call and can hang, fail or stay not-ready on demand.</summary>
internal sealed class FakeSleepable(string serviceId) : ISleepable
{
    private readonly object _gate = new();
    private int _starts;

    public string ServiceId { get; } = serviceId;

    public List<string> Calls { get; } = [];

    public bool DrainHangs { get; set; }

    public bool StopHangs { get; set; }

    public bool StartThrows { get; set; }

    public bool NeverReady { get; set; }

    /// <summary>When set, <see cref="IsReadyAsync"/> waits for this gate, so concurrent wakers can pile up first.</summary>
    public TaskCompletionSource? ReadyGate { get; set; }

    public Action<string>? OnStart { get; set; }

    public int Starts => Volatile.Read(ref _starts);

    public ValueTask DrainAsync(CancellationToken ct)
    {
        Record("drain");
        return DrainHangs ? new ValueTask(new TaskCompletionSource().Task) : ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(CancellationToken ct)
    {
        Record("stop");
        return StopHangs ? new ValueTask(new TaskCompletionSource().Task) : ValueTask.CompletedTask;
    }

    public ValueTask StartAsync(string? version, CancellationToken ct)
    {
        Record("start");
        Interlocked.Increment(ref _starts);
        OnStart?.Invoke(ServiceId);
        return StartThrows ? throw new InvalidOperationException("boom") : ValueTask.CompletedTask;
    }

    public async ValueTask<bool> IsReadyAsync(CancellationToken ct)
    {
        if (ReadyGate is { } gate)
        {
            await gate.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        return !NeverReady;
    }

    private void Record(string call)
    {
        lock (_gate)
        {
            Calls.Add(call);
        }
    }
}

internal sealed class FakeGuard(string serviceId, string? veto = null) : ISleepGuard
{
    public string ServiceId { get; } = serviceId;

    public string? Veto { get; set; } = veto;

    public bool Throws { get; set; }

    public ValueTask<SleepVeto?> CheckAsync(CancellationToken ct) =>
        Throws ? throw new InvalidOperationException("guard down") : ValueTask.FromResult(Veto is null ? null : new SleepVeto(Veto));
}

internal sealed class FakeProvider(ActivationMode mode, bool usable = true) : IActivationProvider
{
    public ActivationMode Mode { get; } = mode;

    public bool Usable { get; set; } = usable;

    public List<string> Installed { get; } = [];

    public ValueTask<ProviderStatus> ProbeAsync(CancellationToken ct) =>
        ValueTask.FromResult(new ProviderStatus(Mode.ToString().ToLowerInvariant(), Usable, [], Usable ? null : "down"));

    public ValueTask InstallAsync(ActivationSpec spec, CancellationToken ct)
    {
        Installed.Add(spec.ServiceId);
        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveAsync(string serviceId, CancellationToken ct) => ValueTask.CompletedTask;
}

internal sealed class FakeEndpoints(params string[] services) : IActivationEndpointSource
{
    public ActivationSpec? SpecFor(string serviceId) =>
        services.Contains(serviceId) ? new ActivationSpec(serviceId, "127.0.0.1:0", "127.0.0.1:1", "wake " + serviceId) : null;
}

internal sealed class FakeDependencies(Dictionary<string, string[]> map) : ISleepDependencySource
{
    public IReadOnlyList<string> HardDependenciesOf(string serviceId) => map.TryGetValue(serviceId, out var deps) ? deps : [];
}

internal sealed class RecordingSink : ISleepWakeEventSink
{
    public List<SleepWakeEvent> Events { get; } = [];

    public ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct)
    {
        lock (Events)
        {
            Events.Add(evt);
        }

        return ValueTask.CompletedTask;
    }

    public IReadOnlyList<SleepWakeEvent> Of(string kind)
    {
        lock (Events)
        {
            return [.. Events.Where(e => e.Kind == kind)];
        }
    }
}

internal sealed class FakeSuspension : IWatchdogSuspension
{
    public List<string> Log { get; } = [];

    public void Suspend(string serviceId, string instanceId, Principal by, string reason) => Log.Add($"suspend {serviceId}/{instanceId} by {by}");

    public void Resume(string serviceId, string instanceId, TimeSpan startupGrace) => Log.Add($"resume {serviceId}/{instanceId}");
}

internal sealed class FakeWatchdogReader(params (string Service, string Instance)[] instances) : IWatchdogReader
{
    public SilenceReport Check() => new(
        [.. instances.Select(i => new WatchdogState(i.Service, i.Instance, Liveness.Alive, null, "0.1.0", 0, 60))],
        DateTimeOffset.UnixEpoch);

    public WatchdogState State(string serviceId, string instanceId) => throw new NotSupportedException();

    public IReadOnlyDictionary<string, IReadOnlyList<string>> FleetVersions() => new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>A coordinator on a fake clock with fakes for everything it talks to. No test here waits on wall time for a timeout.</summary>
internal sealed class SleepFixture
{
    public SleepFixture(
        SleepWakeOptions? options = null,
        Dictionary<string, string[]>? dependencies = null,
        IEnumerable<ISleepGuard>? guards = null,
        IEnumerable<IActivationProvider>? providers = null,
        IActivationEndpointSource? endpoints = null,
        IWatchdogSuspension? suspension = null,
        IWatchdogReader? watchdog = null,
        params string[] sleepables)
    {
        Options = options ?? new SleepWakeOptions { Enabled = true };
        Clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        foreach (var id in sleepables)
        {
            Sleepables[id] = new FakeSleepable(id) { OnStart = StartOrder.Add };
        }

        Coordinator = new SleepCoordinator(
            Clock, Options, Transitions, Sleepables.Values, guards, providers, [Sink],
            endpoints, dependencies is null ? null : new FakeDependencies(dependencies), suspension, watchdog);
        Scheduler = new SleepScheduler(Coordinator, Schedules, Clock, Options);
    }

    public SleepWakeOptions Options { get; }

    public FakeTimeProvider Clock { get; }

    public Dictionary<string, FakeSleepable> Sleepables { get; } = [];

    public List<string> StartOrder { get; } = [];

    public InMemorySleepTransitionStore Transitions { get; } = new();

    public InMemorySleepScheduleStore Schedules { get; } = new();

    public RecordingSink Sink { get; } = new();

    public SleepCoordinator Coordinator { get; }

    public SleepScheduler Scheduler { get; }

    public static Principal Operator { get; } = Principal.User("dom");

    public static Principal Agent { get; } = Principal.Agent("charles");

    public static SleepProfile Profile(
        string id = "llama",
        SleepPolicy defaultPolicy = SleepPolicy.IdleTimeout,
        IEnumerable<SleepPolicy>? allowed = null,
        TimeSpan? idle = null,
        TimeSpan? drain = null,
        params ActivationMode[] activation) =>
        new(id, "gateway", new HashSet<SleepPolicy>(allowed ?? [SleepPolicy.IdleTimeout, SleepPolicy.ScheduledOnly]), defaultPolicy,
            idle ?? TimeSpan.FromMinutes(30), drain ?? TimeSpan.FromSeconds(30), activation.Length == 0 ? [ActivationMode.None] : activation);

    public void Register(string id = "llama", SleepPolicy defaultPolicy = SleepPolicy.IdleTimeout, params ActivationMode[] activation) =>
        Coordinator.Register(Profile(id, defaultPolicy, activation: activation));

    public void Idle(int minutes = 31) => Clock.Advance(TimeSpan.FromMinutes(minutes));

    public Task TickAsync() => Coordinator.TickAsync(CancellationToken.None).AsTask();

    /// <summary>Advances the fake clock until <paramref name="work"/> finishes. A hang in the work is a timeout on the fake clock, not on the wall.</summary>
    public async Task Drive(Task work)
    {
        for (var i = 0; i < 5000 && !work.IsCompleted; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        Assert.True(work.IsCompleted, "the work never finished, even with the fake clock running");
    }

    public SleepState State(string id = "llama") => Coordinator.Status(id).State;

    public async Task SleepAsync(string id = "llama")
    {
        Idle();
        await TickAsync();
        Assert.Equal(SleepState.Sleeping, State(id));
    }

    public Task WakeAsync(string id = "llama", WakeReason reason = WakeReason.Request) =>
        Coordinator.EnsureAwakeAsync(id, reason, Agent, CancellationToken.None).AsTask();
}
