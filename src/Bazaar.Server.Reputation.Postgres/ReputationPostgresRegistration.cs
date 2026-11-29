using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Reputation.Postgres;

/// <summary>Composition for the Postgres side of reputation: the evidence source and the ward outcome listener.</summary>
public static class ReputationPostgresRegistration
{
    /// <summary>
    /// Registers the Postgres evidence source (replacing the empty default of <c>AddBazaarScoreProjection</c>) and
    /// <see cref="WardOutcomeListener"/>, so a recorded failed outcome can admit an agent to the ward. The container must hold an
    /// <c>NpgsqlDataSource</c> (no silent in-memory fallback); without an <c>IWardTriggerIntake</c> the listener does nothing. Call it after the outcome ledger and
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
                : new NoOpOutcomeListener());
        return services;
    }

    private sealed class NoOpOutcomeListener : IOutcomeListener
    {
        public Task OnRecordedAsync(Guid outcomeId, OutcomeRecord resolved, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
