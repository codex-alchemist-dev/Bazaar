using System.Diagnostics;
using Cdax.Core;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The Watchdog's health contract (doc 75 section 5.13). Liveness does no I/O and fails when the detector has not completed a pass
/// for three check intervals. Readiness is about the Watchdog itself: Warn before the first pass and while a critical service is
/// silent (the silence reaches Kodo through its own probe). The soft dependency is <c>kodo</c>. The quick self-test kicks a
/// synthetic instance against an injected clock, advances past the timeout, asserts it is silent, retires it and checks nothing
/// is left behind.
/// </summary>
public sealed class WatchdogModuleHealth(WatchdogRegistry registry, WatchdogDetector detector) : IModuleHealth
{
    /// <inheritdoc />
    public string ModuleId => WatchdogSettingNames.ModuleId;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } = [new("kodo", DependencyKind.Soft)];

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) =>
        ValueTask.FromResult(detector.IsStalled ? HealthResult.Fail("detector_stalled") : HealthResult.Pass());

    /// <inheritdoc />
    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        if (detector.LastCheckAt is null)
        {
            return ValueTask.FromResult(new HealthResult(HealthStatus.Warn, "the detector has not completed a pass yet"));
        }

        var states = detector.Check().States;
        var silentCritical = states
            .Where(s => s.Liveness == Liveness.Silent && registry.TryGetService(s.ServiceId, out var e) && e is { Descriptor.Critical: true })
            .Select(s => s.ServiceId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["services"] = registry.Services.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["silent"] = states.Count(s => s.Liveness == Liveness.Silent).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        return ValueTask.FromResult(silentCritical > 0
            ? new HealthResult(HealthStatus.Warn, "a critical service is silent", facts)
            : new HealthResult(HealthStatus.Pass, null, facts));
    }

    /// <inheritdoc />
    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var passed = SyntheticRun();
        var elapsed = watch.Elapsed < TimeSpan.FromTicks(1) ? TimeSpan.FromTicks(1) : watch.Elapsed;
        return ValueTask.FromResult(passed
            ? new SelfTestResult(HealthStatus.Pass, elapsed, LeftNoResidue: true)
            : new SelfTestResult(HealthStatus.Fail, elapsed, LeftNoResidue: true, "the synthetic instance was not reported silent"));
    }

    /// <summary>Runs a private registry and detector on a manual clock, so the test shares no state with the live ones.</summary>
    private static bool SyntheticRun()
    {
        var clock = new ManualClock();
        var options = new WatchdogOptions();
        var sandbox = new WatchdogRegistry(clock, options);
        var probe = new WatchdogDetector(sandbox, [], clock, options);
        sandbox.Register(new WatchedServiceDescriptor("self-test", WatchdogSettingNames.ModuleId));
        sandbox.Kick("self-test", "probe", "0.0.0");
        var alive = probe.State("self-test", "probe").Liveness == Liveness.Alive;
        clock.Advance(TimeSpan.FromSeconds(options.TimeoutSeconds + 1));
        var silent = probe.State("self-test", "probe").Liveness == Liveness.Silent;
        sandbox.Retire("self-test", "probe", Principal.Service(WatchdogSettingNames.ModuleId), "self-test");
        var gone = probe.State("self-test", "probe").Liveness == Liveness.Unseen;
        return alive && silent && gone;
    }

    /// <summary>A clock a test advances by hand. Public use is only for the self-test and the unit tests.</summary>
    internal sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
