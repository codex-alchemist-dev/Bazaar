using Bazaar.Contracts.Engines;
using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.EngineRelay;

/// <summary>
/// Host composition of the engine relay [PROPOSED] (docs/design/02 stream registry, 20, 40 section 4b item 4). Registers the wire
/// adapters, the <c>engine.relay</c> stream gate, the dispatcher and the relay broker. Every seam the host has not supplied yet
/// (grant reader, taint reader, GC recorder, audit log) gets a fail-closed default at resolve time, whatever the component order, so until the Engines module and the GC recorder
/// are composed no relayed call is allowed. Setting: <c>Engine:Relay:TimeoutSeconds</c> (<c>engine.relay.timeout_seconds</c>).
/// </summary>
public sealed class EngineRelayComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "engine-relay",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without the wire module there is no device connection: the target directory finds no target, the publisher refuses (every
        // relayed call fails at once and fail closed) and the wire handlers and the stream gate are never resolved. The module still starts.
        SoftDependsOn: ["wire"],
        Provides: ["feature:engine-relay"],
        Description: "Relays engine calls from Godot and Roblox adapters to the server; fails closed until grants and the GC recorder are composed.",
        Tags: ["integration", "safety"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarEngineRelay();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStreamGate, EngineRelayStreamGate>());
        services.TryAddSingleton(sp => new EngineToolDispatcher(
            sp.GetService<IEngineGrantReader>() ?? new DenyingEngineGrantReader(),
            sp.GetService<ISessionTaintReader>() ?? new TaintedEngineSessionReader(),
            sp.GetService<IEngineGcRecorder>() ?? new FailingEngineGcRecorder(),
            sp.GetService<IAuditLog>() ?? new FailingAuditLog(),
            time: sp.GetService<TimeProvider>()));
        services.TryAddSingleton(new EngineRelayOptions
        {
            Timeout = TimeSpan.FromSeconds(int.TryParse(configuration["Engine:Relay:TimeoutSeconds"], out var seconds) ? seconds : EngineRelayWire.DefaultTimeoutSeconds),
        });
        services.TryAddSingleton(sp => new EngineRelayBroker(
            sp.GetRequiredService<EngineToolDispatcher>(),
            sp.GetRequiredService<IRelayTargetDirectory>(),
            sp.GetRequiredService<IRelayPublisher>(),
            sp.GetRequiredService<EngineRelayOptions>(),
            sp.GetService<TimeProvider>()));
    }
}

internal sealed class DenyingEngineGrantReader : IEngineGrantReader
{
    public ValueTask<bool> CoversAsync(Guid agentId, string adapterId, string toolName, RiskClass riskClass, string grantId, CancellationToken ct) =>
        ValueTask.FromResult(false);
}

internal sealed class TaintedEngineSessionReader : ISessionTaintReader
{
    public ValueTask<bool> IsHardTaintedAsync(Guid agentId, Guid? sessionId, CancellationToken ct) => ValueTask.FromResult(true);
}

internal sealed class FailingEngineGcRecorder : IEngineGcRecorder
{
    public Task RecordAsync(EngineToolCallRecord record, CancellationToken ct) =>
        throw new InvalidOperationException("No engine GC recorder is composed.");
}

internal sealed class FailingAuditLog : IAuditLog
{
    public Task AppendAsync(AuditEntry e, CancellationToken ct = default) =>
        throw new InvalidOperationException("No audit log is composed.");
}

/// <summary>The relay target directory when the wire module is not installed: no device is ever connected, so a relayed call fails at once.</summary>
internal sealed class NoRelayTargetDirectory : IRelayTargetDirectory
{
    /// <inheritdoc />
    public ValueTask<string?> FindTargetDeviceAsync(CancellationToken ct) => ValueTask.FromResult<string?>(null);
}

/// <summary>The relay publisher when the wire module is not installed: nothing can be sent, so publishing fails.</summary>
/// <param name="part">What is missing.</param>
internal sealed class UnavailableRelayPublisher(Bazaar.Degradation.DegradedPart part) : IRelayPublisher
{
    /// <inheritdoc />
    public ValueTask PublishAsync(string deviceId, EngineRelayRequestEvent relayEvent, CancellationToken ct) =>
        throw new Bazaar.Degradation.PartUnavailableException(part);
}
