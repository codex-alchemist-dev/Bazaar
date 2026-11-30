using Bazaar.Server.Modules.Health;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.ModuleHost.Tests;

/// <summary>A test health contract with a fixed liveness and readiness. Liveness and readiness may throw. It declares nothing and has no self-test.</summary>
internal sealed class TestModuleHealth(
    string id,
    HealthStatus live = HealthStatus.Pass,
    HealthStatus ready = HealthStatus.Pass,
    bool throws = false) : IModuleHealth
{
    public string ModuleId => id;

    public IReadOnlyList<DependencyDeclaration> Dependencies => [];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) =>
        throws ? throw new InvalidOperationException("boom") : ValueTask.FromResult(new HealthResult(live, "live"));

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(new HealthResult(ready, "ready"));

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented());
}
