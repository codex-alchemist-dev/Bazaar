using Bazaar.Server.VmEnvironment.Abstractions;

namespace Bazaar.Server.VmEnvironment;

/// <summary>The converger on an install that lacks a port it needs (no VM backend, no mount manager or no guest channels): it does nothing and says so.</summary>
public sealed class IdleEnvironmentConverger : IAgentEnvironmentConverger
{
    /// <inheritdoc />
    public Task<EnvironmentConvergence> ConvergeAsync(Guid agentId, EnvironmentScope scope, CancellationToken ct) =>
        Task.FromResult(new EnvironmentConvergence(agentId, []));
}
