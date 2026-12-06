using Bazaar.Server.Modules.Health;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.Modules.Tests.Health;

/// <summary>A test module whose probes can be swapped per test. Each default passes.</summary>
internal sealed class FakeModuleHealthContract(string moduleId) : IModuleHealth
{
    public string ModuleId { get; } = moduleId;

    public Func<CancellationToken, ValueTask<HealthResult>> LivenessProbe { get; set; } = Ok;

    public Func<CancellationToken, ValueTask<HealthResult>> ReadinessProbe { get; set; } = Ok;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; set; } = [];

    public Func<SelfTestScope, CancellationToken, ValueTask<SelfTestResult>> SelfTestProbe { get; set; } =
        (_, _) => ValueTask.FromResult(SelfTestResult.NotImplemented());

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => LivenessProbe(ct);

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ReadinessProbe(ct);

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) => SelfTestProbe(scope, ct);

    private static ValueTask<HealthResult> Ok(CancellationToken _) => ValueTask.FromResult(HealthResult.Pass());
}
