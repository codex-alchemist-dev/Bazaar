using Cdax.Setup;
using Npgsql;

namespace Bazaar.Server.DatabaseConnection.Setup;

/// <summary>
/// Applies the plan's <c>database</c> section by verifying it: the host reaches its database through <see cref="IHostConnectionSource"/>
/// and the server's PostgreSQL major is the one the plan names. It creates nothing (the cluster is created by <c>storage bootstrap</c>),
/// so running it again changes nothing. The connection string is never put in a message.
/// </summary>
public sealed class DatabaseConnectionStep(IHostConnectionSource source) : ISetupStep
{
    /// <summary>Stable id, written to the audit row.</summary>
    public const string StepId = "database.connection";

    /// <summary>After the storage step (20), before steps that write data.</summary>
    public const int StepOrder = 25;

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public IReadOnlyCollection<string> Covers => ["database"];

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        try
        {
            await using var lease = await source.AcquireAsync(cancellationToken);
            await using var connection = new NpgsqlConnection(lease.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SHOW server_version_num", connection);
            var text = (string?)await command.ExecuteScalarAsync(cancellationToken);
            if (!int.TryParse(text, out var number))
                return new SetupStepResult(false, "The database did not report its version.");

            var major = number / 10000;
            return major == plan.Database.PostgresMajor
                ? SetupStepResult.Ok
                : new SetupStepResult(false, $"The database runs PostgreSQL {major}, but database.postgresMajor names {plan.Database.PostgresMajor}. A major is never changed by setup.");
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException or TimeoutException)
        {
            return new SetupStepResult(false, $"The host could not open its database ({ex.GetType().Name}). Start the host with this plan so the cluster is up, or run storage bootstrap first.");
        }
    }
}
