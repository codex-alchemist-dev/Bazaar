using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Presence.Sources.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>
/// Commits an agent's queued memory writes when its turn ends (docs/design/08-memory-system.md section 3: "at end of turn"). The turn runner
/// reports turn lifecycle to one <see cref="ITurnActivitySink"/>, so this wraps whatever sink the host has (presence) and forwards every event
/// to it first. A failed flush is logged and never fails the turn; the writes stay queued and spooled for the idle flush.
/// </summary>
public sealed partial class MemoryTurnEndFlushSink(ITurnActivitySink? inner, Func<MemoryToolService> service, ILogger<MemoryTurnEndFlushSink> logger) : ITurnActivitySink
{
    /// <inheritdoc />
    public async ValueTask OnTurnActivityAsync(TurnActivity activity, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (inner is not null)
        {
            await inner.OnTurnActivityAsync(activity, ct).ConfigureAwait(false);
        }

        if (activity.Kind != TurnActivityKind.TurnEnded)
        {
            return;
        }

        try
        {
            await service().FlushTurnAsync(activity.AgentId.ToString("D"), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed flush must not fail the turn; the idle flush retries.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFlushFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The turn-end memory flush failed; the writes stay queued and spooled.")]
    private partial void LogFlushFailed(Exception ex);
}

/// <summary>Host wiring of the turn-end flush. Called by the host after every component has registered, so it wraps the final sink.</summary>
public static class MemoryTurnEndFlushRegistration
{
    /// <summary>Wraps the registered <see cref="ITurnActivitySink"/> (if any) so a turn's end flushes that agent's memory writes.</summary>
    public static IServiceCollection AddMemoryTurnEndFlush(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(ITurnActivitySink));
        if (existing is not null)
        {
            services.Remove(existing);
        }

        services.AddSingleton<ITurnActivitySink>(sp =>
        {
            ITurnActivitySink? inner = existing switch
            {
                null => null,
                { ImplementationInstance: ITurnActivitySink instance } => instance,
                { ImplementationFactory: { } factory } => (ITurnActivitySink)factory(sp),
                { ImplementationType: { } type } => (ITurnActivitySink)ActivatorUtilities.CreateInstance(sp, type),
                _ => null,
            };
            return new MemoryTurnEndFlushSink(
                inner,
                () => sp.GetRequiredService<MemoryToolService>(),
                sp.GetService<ILogger<MemoryTurnEndFlushSink>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<MemoryTurnEndFlushSink>.Instance);
        });
        return services;
    }
}
