using Bazaar.Contracts.Gc;
using Bazaar.Contracts.TimeMachine;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.TimeMachine;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrincipalKind = Bazaar.Contracts.Gc.PrincipalKind;

namespace Bazaar.Server.TimeMachine.Wire;

/// <summary>
/// Wire adapters for <c>replay.frame</c> and <c>replay.fork</c> (docs/design/02, replay and fork requests). The Time Machine
/// module may not reference Bazaar.Server, so this optional wire component adapts its <see cref="ReplayWireHandler"/> to the wire host. The
/// adapters hold no rules: they decode, map the principal, call the handler and map the reply. The per-connection token bucket
/// that already covers <c>gc.history</c> covers these requests too, because it runs before any handler.
/// </summary>
internal static class ReplayWireMapping
{
    /// <summary>The same mapping the GC history handler uses (wire principal kind to GC principal).</summary>
    public static GcPrincipal PrincipalOf(PrincipalRef principal) => new(
        principal.Id,
        principal.Kind switch
        {
            "owner" => PrincipalKind.Owner,
            "human" => PrincipalKind.Human,
            "agent" => PrincipalKind.Agent,
            _ => throw new InvalidOperationException($"Unknown principal kind '{principal.Kind}'."),
        },
        string.Empty);

    public static WireReply ToReply<T>(WireRequestContext context, ReplayWireReply<T> reply) =>
        reply.IsOk
            ? WireReply.Ok(context.Connection.Codec, reply.Value!)
            : WireReply.Fail(reply.ErrorCode!, reply.Message);
}

/// <summary>
/// Builds the <see cref="ReplayWireHandler"/> on first use from whatever the host registered. Returns null while the Time Machine
/// projector or the GC read services are absent, so each adapter answers <c>unsupported</c> instead of failing the host.
/// </summary>
public sealed class ReplayWireHandlerSource(IServiceProvider services)
{
    private readonly Lock _gate = new();
    private ReplayWireHandler? _handler;

    /// <summary>True when a fork target provisioner is registered; without one forks answer <c>unsupported</c>.</summary>
    public bool HasForkTarget => services.GetService<IForkTargetProvisioner>() is not null;

    /// <summary>The handler, or null when a required service is not registered.</summary>
    public ReplayWireHandler? Get()
    {
        if (_handler is not null)
            return _handler;
        var projector = services.GetService<IReplayProjector>();
        var access = services.GetService<IGcReadAccess>();
        var log = services.GetService<IGcLogReader>();
        if (projector is null || access is null || log is null)
            return null;
        lock (_gate)
        {
            // The fork service needs a provisioner; without one the fork adapter answers before it would be used.
            var fork = HasForkTarget ? services.GetService<IForkService>() : null;
            return _handler ??= new ReplayWireHandler(projector, fork ?? new UnboundForkService(), access, log, services.GetService<IReplayPointLister>());
        }
    }

    internal static WireReply NotAvailable() =>
        WireReply.Fail(WireErrorCodes.Unsupported, "Replay is not available on this server.");

    private sealed class UnboundForkService : IForkService
    {
        public Task<ForkResult> ForkAsync(ForkRequest request, CancellationToken ct) =>
            throw new NotSupportedException("No fork target provisioner is bound.");
    }
}

/// <summary><c>replay.frame</c>: a GC rendered at a seq.</summary>
public sealed class ReplayFrameWireAdapter(ReplayWireHandlerSource source) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.ReplayFrame;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<ReplayFrameRequest>();
        var handler = source.Get();
        if (handler is null)
            return ReplayWireHandlerSource.NotAvailable();

        var reply = await handler.FrameAsync(ReplayWireMapping.PrincipalOf(context.Connection.Principal), request, cancellationToken)
            .ConfigureAwait(false);
        return ReplayWireMapping.ToReply(context, reply);
    }
}

/// <summary><c>replay.fork</c>: forks a project GC at a seq. Answers <c>unsupported</c> while no fork target provisioner is bound.</summary>
public sealed class ReplayForkWireAdapter(ReplayWireHandlerSource source) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.ReplayFork;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<ReplayForkRequest>();
        if (!source.HasForkTarget)
            return WireReply.Fail(WireErrorCodes.Unsupported, "Forking is not available on this server yet.");

        var handler = source.Get();
        if (handler is null)
            return ReplayWireHandlerSource.NotAvailable();

        var reply = await handler.ForkAsync(ReplayWireMapping.PrincipalOf(context.Connection.Principal), request, cancellationToken)
            .ConfigureAwait(false);
        return ReplayWireMapping.ToReply(context, reply);
    }
}

/// <summary><c>replay.points</c>: the points in time a GC can be replayed at.</summary>
public sealed class ReplayPointsWireAdapter(ReplayWireHandlerSource source) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.ReplayPoints;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<ReplayPointsRequest>();
        var handler = source.Get();
        if (handler is null)
            return ReplayWireHandlerSource.NotAvailable();

        var reply = await handler.PointsAsync(ReplayWireMapping.PrincipalOf(context.Connection.Principal), request, cancellationToken)
            .ConfigureAwait(false);
        return ReplayWireMapping.ToReply(context, reply);
    }
}

/// <summary>
/// The optional replay wire provider (docs/design/02, replay and fork requests): <c>replay.frame</c>, <c>replay.fork</c> and
/// <c>replay.points</c>. It depends on no module: it works to the extent that the Time Machine and GC read services are registered,
/// and answers <c>unsupported</c> while they are not. Its soft edges are the Time Machine, the GC module and the wire host.
/// </summary>
public sealed class TimeMachineWireComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "time-machine-wire",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["time-machine", "gc", "wire"],
        Provides: ["time-machine:provider:wire"],
        Description: "Optional wire handlers for replay.frame, replay.fork and replay.points; answers unsupported while Time Machine or GC reads are absent.",
        Tags: ["company", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarReplayWire();
    }
}

/// <summary>Registers the replay wire adapters.</summary>
public static class ReplayWireServiceCollectionExtensions
{
    /// <summary>
    /// Registers the three replay wire handlers. Nothing is resolved at registration or at startup: each adapter resolves the Time
    /// Machine and GC read services on its first request and answers <c>unsupported</c> while any is missing. A host without a fork
    /// target provisioner still serves frames; its forks answer <c>unsupported</c>.
    /// </summary>
    public static IServiceCollection AddBazaarReplayWire(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(ReplayWireHandlerSource)))
            return services;
        services.AddSingleton<ReplayWireHandlerSource>();
        services.AddSingleton<IWireRequestHandler>(sp => new ReplayFrameWireAdapter(sp.GetRequiredService<ReplayWireHandlerSource>()));
        services.AddSingleton<IWireRequestHandler>(sp => new ReplayForkWireAdapter(sp.GetRequiredService<ReplayWireHandlerSource>()));
        services.AddSingleton<IWireRequestHandler>(sp => new ReplayPointsWireAdapter(sp.GetRequiredService<ReplayWireHandlerSource>()));
        return services;
    }
}
