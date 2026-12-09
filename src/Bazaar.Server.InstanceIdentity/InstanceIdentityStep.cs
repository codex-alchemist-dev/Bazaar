using Cdax.Setup;

namespace Bazaar.Server.InstanceIdentity;

/// <summary>
/// The setup step that creates the instance id (docs/design/48 section 12, PROPOSED): a UUIDv7 generated once and stored in
/// <c>privacy_settings.instance_id</c>. Idempotent, so a second apply finds the id and changes nothing. Setup is where the id is born on a
/// new install; <see cref="InstanceIdentityStartup"/> covers installs that were set up before this step existed. It fails closed: with no
/// store or no database the step fails and says so, and no id is invented. It writes no personal data, and its message names no value.
/// </summary>
public sealed class InstanceIdentityStep(IInstanceIdProvisioner provisioner) : ISetupStep
{
    /// <summary>Stable id, written to the audit row.</summary>
    public const string StepId = "instance.identity";

    /// <summary>After the owner step (60) and before the first-run seed (135): no step depends on the id, it only has to exist after apply.</summary>
    public const int StepOrder = 132;

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var id = await provisioner.EnsureAsync(cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(id)
                ? new SetupStepResult(false, "The instance id could not be stored.")
                : SetupStepResult.Ok;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SetupStepResult(false, "The instance id could not be created: the database is unavailable or the migration has not run.");
        }
    }

    // No rollback: the id is never removed once created. It names the instance in exports, so a later failed step must not change it.
}
