using System.Diagnostics;
using Cdax.Core;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The framework's health contract (doc 76 section 5.7). Liveness: the registry is loaded. Readiness: at least one provider is
/// registered and the file store is reachable. The audit dependency is declared hard, so the host rolls it up. Self-test: every provider
/// that offers a built-in fixture runs it, and the test fails if any of them does; with no fixture anywhere it is Unknown, never Pass.
/// </summary>
internal sealed class ExportFrameworkHealth(ComponentManifest manifest, ExportRegistry registry, IExportFileStore files) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
    [
        .. manifest.DependsOn.Select(d => new DependencyDeclaration(d, DependencyKind.Hard)),
        .. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft)),
    ];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public async ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverage"] = "probes",
            ["providers"] = registry.Providers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (registry.Providers.Count == 0)
        {
            return new HealthResult(HealthStatus.Fail, "no export provider is registered", facts);
        }

        bool reachable;
        try
        {
            reachable = await files.IsReachableAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reachable = false;
        }

        return reachable ? new HealthResult(HealthStatus.Pass, null, facts) : new HealthResult(HealthStatus.Fail, "the file store is not reachable", facts);
    }

    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var ran = 0;
        var failed = new List<string>();
        foreach (var provider in registry.Providers.OfType<IExportProviderSelfTest>())
        {
            ran++;
            string? problem;
            try
            {
                problem = await provider.SelfTestAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problem = "threw";
            }

            if (problem is not null)
            {
                failed.Add(((IExportProvider)provider).Id);
            }
        }

        var took = Stopwatch.GetElapsedTime(start);
        if (failed.Count > 0)
        {
            return new SelfTestResult(HealthStatus.Fail, took, true, "self-test failed: " + string.Join(", ", failed));
        }

        return ran == 0
            ? new SelfTestResult(HealthStatus.Unknown, took, true, "no provider offers a self-test")
            : new SelfTestResult(HealthStatus.Pass, took, true, null);
    }
}
