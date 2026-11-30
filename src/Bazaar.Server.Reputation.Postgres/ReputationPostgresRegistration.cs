using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bazaar.Server.Reputation.Postgres;

/// <summary>Composition for the Postgres side of reputation: the evidence source and the ward outcome listener.</summary>
public static partial class ReputationPostgresRegistration
{
    /// <summary>
    /// Registers the Postgres evidence source (replacing the empty default of <c>AddBazaarScoreProjection</c>) and
    /// <see cref="WardOutcomeListener"/>, so a recorded failed outcome can admit an agent to the ward. The container must hold an
    /// <c>NpgsqlDataSource</c> (no silent in-memory fallback); without an <c>IWardTriggerIntake</c> the listener only logs that the ward is unavailable. Call it after the outcome ledger and
    /// Psych Ward registrations.
    /// </summary>
    public static IServiceCollection AddReputationPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IEvidenceSource>(sp =>
            new PgEvidenceSource(sp.GetRequiredService<NpgsqlDataSource>())));
        services.TryAddSingleton(new OutcomeWardWatcherOptions());
        services.AddSingleton<IOutcomeListener>(sp =>
            sp.GetService<IWardTriggerIntake>() is { } intake
                ? new WardOutcomeListener(new OutcomeWardWatcher(new PgOutcomeWindowSource(sp.GetRequiredService<NpgsqlDataSource>()), intake, sp.GetRequiredService<OutcomeWardWatcherOptions>()))
                : new UnavailableOutcomeListener(sp.GetService<ILoggerFactory>()?.CreateLogger("Bazaar.Server.Reputation.Ward")));
        return services;
    }

    /// <summary>Used when no <see cref="IWardTriggerIntake"/> is bound: a recorded outcome cannot reach the ward, and the log says so.</summary>
    private sealed partial class UnavailableOutcomeListener(ILogger? logger) : IOutcomeListener
    {
        public Task OnRecordedAsync(Guid outcomeId, OutcomeRecord resolved, CancellationToken cancellationToken)
        {
            if (logger is not null && resolved.X == 0m)
            {
                LogUnavailable(logger, outcomeId);
            }

            return Task.CompletedTask;
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "Psych Ward unavailable: IWardTriggerIntake not bound; failed outcome {OutcomeId} was not checked for ward admission")]
        private static partial void LogUnavailable(ILogger logger, Guid outcomeId);
    }
}
