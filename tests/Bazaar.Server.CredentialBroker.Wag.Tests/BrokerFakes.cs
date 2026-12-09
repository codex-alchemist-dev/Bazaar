using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

// Minimal stand-ins for the broker's ports, so the real CredentialBroker (built through its own DI registration) runs with the real WAG handler.

internal sealed class CapturingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        lock (Entries)
        {
            Entries.Add(e);
        }

        return Task.CompletedTask;
    }
}

internal sealed class MemoryLeaseStore : ICredentialLeaseStore
{
    public List<CredentialLease> Leases { get; } = [];

    public Task<CredentialLease?> IssueAsync(LeaseId id, string agentId, CredentialId credentialId, string scope, DateTimeOffset expiresAt, Guid? approvalId, CancellationToken ct = default)
    {
        var lease = new CredentialLease(id, agentId, credentialId, scope, expiresAt - TimeSpan.FromMinutes(5), expiresAt, null, approvalId);
        Leases.Add(lease);
        return Task.FromResult<CredentialLease?>(lease);
    }

    public Task<CredentialLease?> GetAsync(LeaseId id, string agentId, CancellationToken ct = default) =>
        Task.FromResult(Leases.FirstOrDefault(l => l.Id == id && l.AgentId == agentId && l.RevokedAt is null));

    public Task<IReadOnlyList<CredentialLease>> ListActiveAsync(string agentId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CredentialLease>>([.. Leases.Where(l => l.AgentId == agentId && l.RevokedAt is null)]);

    public Task<bool> IsApprovalUsedAsync(Guid approvalId, CancellationToken ct = default) => Task.FromResult(false);

    public Task RevokeAsync(RevocationScope scope, CancellationToken ct = default)
    {
        for (var i = 0; i < Leases.Count; i++)
        {
            if (scope is GlobalRevocation || (scope is AgentRevocation a && a.AgentId == Leases[i].AgentId))
            {
                Leases[i] = Leases[i] with { RevokedAt = DateTimeOffset.UnixEpoch };
            }
        }

        return Task.CompletedTask;
    }

    public Task RevokeAgentAsync(string agentId, CancellationToken ct = default) => RevokeAsync(new AgentRevocation(agentId), ct);
}

internal sealed class MemoryGrantSource : IAgentGrantSource
{
    public Dictionary<(string Agent, string Service), AgentGrant> Grants { get; } = [];

    public Task<AgentGrant?> GetGrantAsync(string agentId, string service, CancellationToken ct = default) =>
        Task.FromResult(Grants.TryGetValue((agentId, service), out var g) ? g : null);
}

internal sealed class NoGitHub : IGitHubAppTokenPort
{
    public ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(string agentId, long installationId, IReadOnlyList<string> repositoryNames, IReadOnlyDictionary<string, string> permissions, TimeSpan lifetime, CancellationToken cancellationToken) =>
        throw new NotSupportedException("these tests lease no GitHub token");
}

internal sealed class MemoryKillSwitch : IKillSwitchReader
{
    public HashSet<string> Frozen { get; } = [];

    public ValueTask<bool> IsFrozenAsync(string agentId, CancellationToken ct = default) => ValueTask.FromResult(Frozen.Contains(agentId));

    public ValueTask<KillSwitchDecision> EvaluateAsync(string agentId, ToolEffect effect, CancellationToken ct = default) =>
        ValueTask.FromResult(Frozen.Contains(agentId) ? KillSwitchDecision.Deny(KillSwitchScope.Agent, "frozen") : KillSwitchDecision.Allow);
}

internal sealed class MemoryRevocations : IBrokerRevocationStore
{
    public Task RevokeLeaseAsync(LeaseId lease, CancellationToken ct = default) => Task.CompletedTask;

    public Task RevokeSecretAsync(CredentialId credential, CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> IsLeaseRevokedAsync(LeaseId lease, CancellationToken ct = default) => Task.FromResult(false);

    public Task<bool> IsSecretRevokedAsync(CredentialId credential, CancellationToken ct = default) => Task.FromResult(false);
}

internal sealed class CleanAgents : IAgentStateReader
{
    public SessionTaint TaintFor(string agentId) => new(TaintState.Clean, []);

    public bool IsQuarantined(string agentId) => false;
}
