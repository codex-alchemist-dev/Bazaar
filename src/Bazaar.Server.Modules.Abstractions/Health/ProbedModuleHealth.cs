using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Modules.Health;

/// <summary>What one <see cref="ModuleProbe"/> found.</summary>
public enum ProbeOutcome
{
    /// <summary>The thing the probe checks is present and usable.</summary>
    Ok,

    /// <summary>The thing is not wired in this install (module off or seam unused): readiness warns, it does not fail.</summary>
    NotWired,

    /// <summary>The thing is wired but broken: readiness fails.</summary>
    Broken,
}

/// <summary>
/// One named, side-effect-free readiness check of a module (doc 46 section 10.2). A probe never returns or logs exception text: a throw is
/// <see cref="ProbeOutcome.Broken"/> and the contract reports only the probe's name.
/// </summary>
public sealed record ModuleProbe(string Name, Func<IServiceProvider, CancellationToken, ValueTask<ProbeOutcome>> Check)
{
    /// <summary>A probe that passes when <typeparamref name="TService"/> is registered and its factory runs; absent is <see cref="ProbeOutcome.NotWired"/>.</summary>
    public static ModuleProbe Resolves<TService>(string? name = null)
        where TService : class =>
        new(name ?? typeof(TService).Name, (sp, _) =>
            ValueTask.FromResult(sp.GetService<TService>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok));

    /// <summary>A probe with a custom synchronous check.</summary>
    public static ModuleProbe Of(string name, Func<IServiceProvider, ProbeOutcome> check) =>
        new(name, (sp, _) => ValueTask.FromResult(check(sp)));
}

/// <summary>
/// A module's own health contract built from named probes (doc 46 section 10): readiness runs every probe and rolls them up (any
/// broken probe fails, any not-wired probe warns, else pass), liveness stays free of I/O, and the self-test runs the same probes and says
/// so. Facts carry <c>coverage=probes</c> and the probe count, never the manifest marker.
/// </summary>
public sealed class ProbedModuleHealth : IModuleHealth
{
    private readonly ManifestModuleHealth _manifest;
    private readonly IServiceProvider _services;
    private readonly IReadOnlyList<ModuleProbe> _probes;

    /// <summary>Creates the contract for <paramref name="manifest"/> over <paramref name="probes"/>.</summary>
    public ProbedModuleHealth(ComponentManifest manifest, IServiceProvider services, IReadOnlyList<ModuleProbe> probes)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _manifest = new ManifestModuleHealth(manifest);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _probes = probes ?? throw new ArgumentNullException(nameof(probes));
        if (probes.Count == 0)
        {
            throw new ArgumentException("A probed contract needs at least one probe; use AddModuleHealth(manifest) otherwise.", nameof(probes));
        }
    }

    /// <inheritdoc />
    public string ModuleId => _manifest.ModuleId;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies => _manifest.Dependencies;

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => HealthResultPass();

    /// <inheritdoc />
    public async ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        (List<string> broken, List<string> notWired) = await RunAsync(ct).ConfigureAwait(false);
        Dictionary<string, string> facts = new(StringComparer.Ordinal)
        {
            ["coverage"] = "probes",
            ["probes"] = _probes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (broken.Count > 0)
        {
            return new HealthResult(HealthStatus.Fail, "broken: " + string.Join(", ", broken), facts);
        }

        return notWired.Count > 0
            ? new HealthResult(HealthStatus.Warn, "not wired: " + string.Join(", ", notWired), facts)
            : new HealthResult(HealthStatus.Pass, null, facts);
    }

    /// <inheritdoc />
    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        HealthResult ready = await ReadinessAsync(ct).ConfigureAwait(false);
        TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        // Probes only read; nothing is left behind. A warn is reported as unknown: the check could not run in full.
        HealthStatus status = ready.Status == HealthStatus.Warn ? HealthStatus.Unknown : ready.Status;
        return new SelfTestResult(status, took, true, ready.Reason);
    }

    private static ValueTask<HealthResult> HealthResultPass() => ValueTask.FromResult(HealthResult.Pass());

    private async ValueTask<(List<string> Broken, List<string> NotWired)> RunAsync(CancellationToken ct)
    {
        List<string> broken = [];
        List<string> notWired = [];
        foreach (ModuleProbe probe in _probes)
        {
            ProbeOutcome outcome;
            try
            {
                outcome = await probe.Check(_services, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                outcome = ProbeOutcome.Broken;
            }

            if (outcome == ProbeOutcome.Broken)
            {
                broken.Add(probe.Name);
            }
            else if (outcome == ProbeOutcome.NotWired)
            {
                notWired.Add(probe.Name);
            }
        }

        return (broken, notWired);
    }
}
