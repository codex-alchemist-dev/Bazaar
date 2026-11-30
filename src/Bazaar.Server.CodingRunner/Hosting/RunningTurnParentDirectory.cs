using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingRunner;

/// <summary>
/// Binds <see cref="IRuntimeSubagentParentDirectory"/> to the running-turn registry (doc 06, "Running-turn registry"). A turn the
/// registry does not hold is not running, so the lookup returns null and the spawn is refused; nothing is defaulted.
/// </summary>
public sealed class RunningTurnParentDirectory : IRuntimeSubagentParentDirectory
{
    private readonly IRunningTurnRegistry _registry;

    /// <summary>Creates the directory over the registry.</summary>
    public RunningTurnParentDirectory(IRunningTurnRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <inheritdoc />
    public ValueTask<RuntimeSubagentParent?> FindAsync(Guid parentTurnId, CancellationToken cancellationToken)
    {
        var info = _registry.TryGet(parentTurnId);
        return ValueTask.FromResult<RuntimeSubagentParent?>(info is null
            ? null
            : new RuntimeSubagentParent(
                info.AgentId,
                info.SessionId,
                info.LeaseHolder,
                info.ToolAllowlist,
                info.StepCap,
                info.TriggerGcId,
                info.TriggerGcSeq));
    }
}

/// <summary>The parent directory when the running-turn registry is not installed: no turn is running, so every spawn is refused.</summary>
internal sealed class NoRuntimeSubagentParents : IRuntimeSubagentParentDirectory
{
    internal static NoRuntimeSubagentParents Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<RuntimeSubagentParent?> FindAsync(Guid parentTurnId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<RuntimeSubagentParent?>(null);
}

/// <summary>Registration for <see cref="RunningTurnParentDirectory"/>.</summary>
public static class RunningTurnParentDirectoryExtensions
{
    /// <summary>
    /// Registers the in-process running-turn registry and binds <see cref="IRuntimeSubagentParentDirectory"/> to it. A directory
    /// the host registered earlier is kept.
    /// </summary>
    public static IServiceCollection AddRunningTurnParentDirectory(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddRunningTurnRegistry();
        services.TryAddSingletonOrUnavailable<IRuntimeSubagentParentDirectory>(
            "coding-runner",
            "subagent-parent-directory",
            [typeof(IRunningTurnRegistry)],
            sp => new RunningTurnParentDirectory(sp.GetRequiredService<IRunningTurnRegistry>()),
            _ => NoRuntimeSubagentParents.Instance);
        return services;
    }
}
