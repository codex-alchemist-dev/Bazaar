using Cdax.Kodo.Modules;

namespace Bazaar.Server.Souls;

/// <summary>
/// The Souls binding module's health contract (doc 46 section 10, D10). The self-test is the reconciliation: any Soul stamp in
/// the GC log that names a missing version fails it, and Kodo reports that.
/// </summary>
public sealed class SoulBindingsHealth(ISoulStampReconciler reconciler, TimeProvider? time = null) : IModuleHealth
{
    /// <summary>The module id Kodo reports under.</summary>
    public const string Id = "souls.bindings";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public string ModuleId => Id;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } = [];

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    /// <inheritdoc />
    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    /// <inheritdoc />
    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        try
        {
            var dangling = await reconciler.FindDanglingAsync(ISoulStampReconciler.DefaultLimit, ct).ConfigureAwait(false);
            return dangling.Count == 0
                ? new SelfTestResult(HealthStatus.Pass, _time.GetElapsedTime(started))
                : new SelfTestResult(HealthStatus.Fail, _time.GetElapsedTime(started), Reason: $"{dangling.Count} Soul stamp(s) in the GC log name a missing version");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new SelfTestResult(HealthStatus.Unknown, _time.GetElapsedTime(started), Reason: "the reconciliation could not read the GC log");
        }
    }
}
