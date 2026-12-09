using Bazaar.Degradation;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CredentialBroker.Tests;

internal sealed class CapturingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }

    public IEnumerable<string> Kinds => Entries.Select(e => e.Kind);
}

internal sealed class FakeLeaseStore : ICredentialLeaseStore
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

internal sealed class FakeGrantSource : IAgentGrantSource
{
    public Dictionary<(string Agent, string Service), AgentGrant> Grants { get; } = [];

    public Task<AgentGrant?> GetGrantAsync(string agentId, string service, CancellationToken ct = default) =>
        Task.FromResult(Grants.TryGetValue((agentId, service), out var g) ? g : null);
}

internal sealed class FakeTokenPort : IGitHubAppTokenPort
{
    public List<(string Agent, IReadOnlyList<string> Repos, IReadOnlyDictionary<string, string> Permissions, TimeSpan Lifetime)> Calls { get; } = [];

    public bool Fail { get; set; }

    public ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(string agentId, long installationId, IReadOnlyList<string> repositoryNames, IReadOnlyDictionary<string, string> permissions, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new InvalidOperationException("mint failed");
        }

        Calls.Add((agentId, repositoryNames, permissions, lifetime));
        return ValueTask.FromResult(new IdentityInstallationToken("ghs_secret_token_value", DateTimeOffset.UtcNow.AddHours(1)));
    }
}

internal sealed class FakeKillSwitch : IKillSwitchReader
{
    public HashSet<string> Frozen { get; } = [];

    public bool Global { get; set; }

    public ValueTask<bool> IsFrozenAsync(string agentId, CancellationToken ct = default) => ValueTask.FromResult(Global || Frozen.Contains(agentId));

    public ValueTask<KillSwitchDecision> EvaluateAsync(string agentId, ToolEffect effect, CancellationToken ct = default) =>
        ValueTask.FromResult(Global || Frozen.Contains(agentId) ? KillSwitchDecision.Deny(KillSwitchScope.Agent, "frozen") : KillSwitchDecision.Allow);
}

internal sealed class FakeRevocationStore : IBrokerRevocationStore
{
    public HashSet<LeaseId> Leases { get; } = [];

    public HashSet<CredentialId> Secrets { get; } = [];

    public Task RevokeLeaseAsync(LeaseId lease, CancellationToken ct = default)
    {
        Leases.Add(lease);
        return Task.CompletedTask;
    }

    public Task RevokeSecretAsync(CredentialId credential, CancellationToken ct = default)
    {
        Secrets.Add(credential);
        return Task.CompletedTask;
    }

    public Task<bool> IsLeaseRevokedAsync(LeaseId lease, CancellationToken ct = default) => Task.FromResult(Leases.Contains(lease));

    public Task<bool> IsSecretRevokedAsync(CredentialId credential, CancellationToken ct = default) => Task.FromResult(Secrets.Contains(credential));
}

internal sealed class FakeAgentState : IAgentStateReader
{
    public HashSet<string> Quarantined { get; } = [];

    public HashSet<string> HardTainted { get; } = [];

    public SessionTaint TaintFor(string agentId) => HardTainted.Contains(agentId) ? new SessionTaint(TaintState.Hard, []) : new SessionTaint(TaintState.Clean, []);

    public bool IsQuarantined(string agentId) => Quarantined.Contains(agentId);
}

internal sealed class FakeRotationStateStore : IRotationStateStore
{
    public Dictionary<string, DateTimeOffset> Last { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<DateTimeOffset?> GetLastRotatedAsync(string secretClass, CancellationToken ct = default) =>
        Task.FromResult<DateTimeOffset?>(Last.TryGetValue(secretClass, out var at) ? at : null);

    public Task SetLastRotatedAsync(string secretClass, DateTimeOffset at, CancellationToken ct = default)
    {
        Last[secretClass] = at;
        return Task.CompletedTask;
    }
}

internal sealed class FakeSecretClass(string name) : IRotatableSecretClass
{
    public string Name { get; } = name;

    public bool TestCallPasses { get; set; } = true;

    /// <summary>When set, the re-wrap throws it (a class that waits for the owner's key).</summary>
    public Exception? RewrapThrows { get; set; }

    public string ActiveKey { get; private set; } = "old";

    public List<string> Steps { get; } = [];

    public Task<string> RewrapAsync(CancellationToken ct)
    {
        Steps.Add("rewrap");
        return RewrapThrows is { } e ? Task.FromException<string>(e) : Task.FromResult("new");
    }

    public Task<bool> TestCallAsync(string candidate, CancellationToken ct)
    {
        Steps.Add("test");
        return Task.FromResult(TestCallPasses);
    }

    public Task RetireOldAsync(string candidate, CancellationToken ct)
    {
        Steps.Add("retire");
        ActiveKey = candidate;
        return Task.CompletedTask;
    }

    public Task DiscardAsync(string candidate, CancellationToken ct)
    {
        Steps.Add("discard");
        return Task.CompletedTask;
    }
}
