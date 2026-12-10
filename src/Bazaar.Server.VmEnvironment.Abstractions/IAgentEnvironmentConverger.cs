using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmEnvironment.Abstractions;

/// <summary>What one pass did for one VM of an agent (doc 16 "Environment convergence").</summary>
public enum EnvironmentStepOutcome
{
    /// <summary>Nothing was needed: the VM is running and its workspace is mounted, or it is not in a state this pass acts on.</summary>
    Unchanged,

    /// <summary>The VM was started.</summary>
    Started,

    /// <summary>The start was refused (containment, a start guard, or the VM's state). Nothing was started; a later pass tries again.</summary>
    StartRefused,

    /// <summary>The VM is running but its guest has not said Hello yet, so the workspace cannot be mounted. A later pass tries again.</summary>
    WaitingForGuest,

    /// <summary>The agent's work share was mounted read-write into the VM.</summary>
    WorkspaceMounted,

    /// <summary>The mount manager refused the workspace mount. The reason is in the step's message.</summary>
    MountRefused,

    /// <summary>A start or mount threw. The message names the exception type only.</summary>
    Failed,
}

/// <summary>What a pass may do.</summary>
public enum EnvironmentScope
{
    /// <summary>Start Stopped or Saved VMs and mount the workspace of running ones. Used for a freshly hired agent.</summary>
    StartAndMount,

    /// <summary>Only mount the workspace of running VMs. Used by the background sweep, which must not undo an idle save.</summary>
    MountOnly,
}

/// <summary>One step of one pass.</summary>
/// <param name="VmId">The VM the step is about.</param>
/// <param name="Os">The VM's guest OS.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Message">A short human-readable detail. Never a secret or a host path.</param>
public sealed record EnvironmentStep(Guid VmId, VmGuestOs Os, EnvironmentStepOutcome Outcome, string Message);

/// <summary>The result of one pass over one agent.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Steps">One entry per VM the agent has that is not retired.</param>
public sealed record EnvironmentConvergence(Guid AgentId, IReadOnlyList<EnvironmentStep> Steps)
{
    /// <summary>True when every VM is running with its workspace mounted (or has nothing left to do).</summary>
    public bool Settled => Steps.All(s => s.Outcome is EnvironmentStepOutcome.Unchanged or EnvironmentStepOutcome.WorkspaceMounted);
}

/// <summary>
/// Brings an agent's VM pair to the state a hire needs (doc 16): started, with the agent's one host work share mounted into both
/// VMs. It acts on rows that already exist; the VM module creates them. It is idempotent and never throws except for cancellation.
/// </summary>
public interface IAgentEnvironmentConverger
{
    /// <summary>Runs one pass over the agent's VMs.</summary>
    Task<EnvironmentConvergence> ConvergeAsync(Guid agentId, EnvironmentScope scope, CancellationToken ct);
}
