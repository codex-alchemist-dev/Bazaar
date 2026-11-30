using System.Diagnostics;
using System.Globalization;
using Cdax.Core;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// The SleepWake health contract (doc 75 section 5.13). Liveness does no I/O: the coordinator loop stamp must be recent. Readiness
/// is Pass when every sleeping service has a usable activation path, Warn while a profile is degraded for want of a provider, and
/// Fail only when a sleeping service has no usable path (a service that cannot be woken is unavailable). Soft dependencies are
/// <c>watchdog</c> and <c>kodo</c>. The quick self-test drives a fake sleepable through Running, Draining, Sleeping and Waking on a
/// manual clock; the Full scope runs the same (the relay-on-loopback variant lives with the ActivationProxy provider's own tests).
/// </summary>
public sealed class SleepWakeModuleHealth(SleepCoordinator coordinator, TimeProvider clock, SleepWakeOptions options) : IModuleHealth
{
    /// <inheritdoc />
    public string ModuleId => SleepWakeSettingNames.ModuleId;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [new("watchdog", DependencyKind.Soft), new("kodo", DependencyKind.Soft)];

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) =>
        ValueTask.FromResult(clock.GetUtcNow() - coordinator.LastTickAt > TimeSpan.FromSeconds(3L * options.ScheduleTickSeconds)
            ? HealthResult.Fail("the coordinator loop has not ticked for three intervals")
            : HealthResult.Pass());

    /// <inheritdoc />
    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        var all = coordinator.All();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["enabled"] = options.Enabled ? "true" : "false",
            ["sleeping"] = all.Count(s => s.State == SleepState.Sleeping).ToString(CultureInfo.InvariantCulture),
        };

        var cut = all.FirstOrDefault(s => s.State == SleepState.Sleeping && !coordinator.IsActivationIntact(s.ServiceId));
        if (cut is not null)
        {
            return ValueTask.FromResult(new HealthResult(HealthStatus.Fail, "activation_unavailable", facts));
        }

        var degraded = all.Any(s => s.State == SleepState.NeverSleeps && s.Reason?.StartsWith("no usable", StringComparison.Ordinal) == true);
        return ValueTask.FromResult(degraded
            ? new HealthResult(HealthStatus.Warn, "a profile is degraded: no usable activation provider", facts)
            : new HealthResult(HealthStatus.Pass, null, facts));
    }

    /// <inheritdoc />
    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var passed = await SyntheticRunAsync(ct).ConfigureAwait(false);
        var elapsed = watch.Elapsed < TimeSpan.FromTicks(1) ? TimeSpan.FromTicks(1) : watch.Elapsed;
        return passed
            ? new SelfTestResult(HealthStatus.Pass, elapsed, LeftNoResidue: true)
            : new SelfTestResult(HealthStatus.Fail, elapsed, LeftNoResidue: true, "the synthetic service did not go Running, Sleeping, Running");
    }

    private static async Task<bool> SyntheticRunAsync(CancellationToken ct)
    {
        var manual = new ManualClock();
        var sandbox = new SleepWakeOptions { Enabled = true };
        var sleepable = new SelfTestSleepable();
        var machine = new SleepCoordinator(manual, sandbox, new InMemorySleepTransitionStore(8), [sleepable]);
        machine.Register(new SleepProfile(
            "self-test", "self-test", new HashSet<SleepPolicy> { SleepPolicy.IdleTimeout }, SleepPolicy.IdleTimeout,
            TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5), [ActivationMode.None]));
        var running = machine.Status("self-test").State == SleepState.Running;
        manual.Advance(TimeSpan.FromMinutes(2));
        await machine.TickAsync(ct).ConfigureAwait(false);
        var slept = machine.Status("self-test").State == SleepState.Sleeping && sleepable.Stopped;
        await machine.EnsureAwakeAsync("self-test", WakeReason.SelfTest, SleepWakeSettingNames.Actor, ct).ConfigureAwait(false);
        return running && slept && machine.Status("self-test").State == SleepState.Running && sleepable.Started;
    }

    private sealed class SelfTestSleepable : ISleepable
    {
        public string ServiceId => "self-test";

        public bool Stopped { get; private set; }

        public bool Started { get; private set; }

        public ValueTask DrainAsync(CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask StopAsync(CancellationToken ct)
        {
            Stopped = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask StartAsync(string? version, CancellationToken ct)
        {
            Started = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> IsReadyAsync(CancellationToken ct) => ValueTask.FromResult(Started);
    }

    /// <summary>A clock a test advances by hand.</summary>
    internal sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
