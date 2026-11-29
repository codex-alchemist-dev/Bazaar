using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gateway;
using Bazaar.Server.ThinkingGc;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>Builds a <see cref="TurnRunner"/> over the Postgres agent stores, as the host does.</summary>
internal static class PgTurnRunner
{
    public static TurnRunner Create(
        NpgsqlDataSource dataSource,
        IModelGateway gateway,
        IToolDispatcher dispatcher,
        TurnRunnerOptions? options = null,
        IThinkingRecorder? thinking = null,
        TurnActivityReporter? activity = null) =>
        new(
            new LeaseRepository(dataSource),
            new TurnRepository(dataSource),
            new TurnStepRepository(dataSource),
            new InboxRepository(dataSource),
            gateway,
            dispatcher,
            options,
            thinking,
            activity);
}
