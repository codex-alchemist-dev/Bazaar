using System.Collections.Concurrent;
using Cdax.Setup;

namespace Bazaar.Server.Setup.IdentityKek;

/// <summary>
/// Applies the <c>custody</c> section (doc 45 step 5): writes the bootstrap key reference to <see cref="CustodyHostConfig"/>. The section
/// also owns <c>custody.auditAnchorTarget</c>, which has no store yet (the audit export target setting is an enum, not a URL). A plan
/// that sets it is refused with that reason, never silently dropped. The reference is checked to be a reference of the plan's provider
/// family, so a literal secret is refused.
/// </summary>
public sealed class CustodyHostConfigStep(Func<string> dataRoot) : ISetupStep
{
    /// <summary>Order next to the identity KEK step.</summary>
    public const int StepOrder = 1505;

    private readonly ConcurrentDictionary<string, byte[]?> _previousByPlanHash = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => "custody.hostconfig";

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public IReadOnlyCollection<string> Covers { get; } = ["custody"];

    /// <inheritdoc />
    public Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        var custody = plan.Custody;
        if (!string.IsNullOrEmpty(custody.AuditAnchorTarget))
        {
            return Task.FromResult(new SetupStepResult(false, "custody.auditAnchorTarget has no store yet (doc 45 step 5); remove it from the plan."));
        }

        if (string.IsNullOrWhiteSpace(custody.KekRef))
        {
            return Task.FromResult(new SetupStepResult(true, "No key reference in the plan; the server default stays."));
        }

        var prefix = custody.KekRef.IndexOf(':', StringComparison.Ordinal);
        if (prefix <= 0 || !string.Equals(custody.KekRef[..prefix], custody.KekProvider, StringComparison.Ordinal))
        {
            return Task.FromResult(new SetupStepResult(false, "custody.kekRef must be a reference of the custody.kekProvider form."));
        }

        try
        {
            var previous = CustodyHostConfig.Write(dataRoot(), custody.KekRef);
            _previousByPlanHash.TryAdd(context.PlanHash, previous);
            return Task.FromResult(new SetupStepResult(true, "Key reference written to the host configuration file."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Task.FromResult(new SetupStepResult(false, "The host configuration file could not be written."));
        }
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        if (_previousByPlanHash.TryRemove(context.PlanHash, out var previous))
        {
            CustodyHostConfig.Restore(dataRoot(), previous);
        }

        return Task.CompletedTask;
    }
}
