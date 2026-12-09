using System.Globalization;
using System.Text.RegularExpressions;
using Bazaar.Degradation;
using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// The credential broker (doc 15, doc 48 section 10, DECIDED). Rules, in the order they run:
/// <list type="number">
/// <item>Every call first asks the kill switch. A frozen agent gets nothing and all its leases are revoked in one step.</item>
/// <item>A lease is for one agent. A GitHub lease is narrowed to exactly one repository, with permissions no wider than the agent's grant.</item>
/// <item>The ttl is short. A ttl above the effective ceiling is refused (typed reason <see cref="BrokerRefusal.TtlAboveCeiling"/>), never clamped,
/// so a caller cannot get less than it asked for without knowing.</item>
/// <item>The owner-class credential is never leased.</item>
/// <item>The audit entry is written before the lease is stored. If it fails, nothing is leased.</item>
/// </list>
/// A cookie lease is a reference the proxy resolves. The cookie value never enters the lease, and a GitHub token is returned only to the
/// host-side caller as a <see cref="SecretValue"/>.
/// </summary>
internal sealed partial class CredentialBroker(
    CredentialBrokerOptions options,
    ICredentialLeaseStore leases,
    ICredentialDirectory directory,
    IAgentGrantSource grants,
    IGitHubAppTokenPort tokens,
    IKillSwitchReader killSwitch,
    IBrokerRevocationStore revocations,
    IAgentStateReader agents,
    BrokerAuditor audit,
    TimeProvider time,
    IEnumerable<ILeaseObserver> observers) : ICredentialBroker
{
    private const string _gitHubScope = "gh-repo:";
    private const string _cookieScope = "cookie-ref:";

    private readonly ILeaseObserver[] _observers = [.. observers];
    private int _clampsAudited;

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryName();

    /// <inheritdoc />
    public async Task<LeaseOutcome> LeaseAsync(BrokerLeaseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuditClampsOnceAsync(ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(request.AgentId) || string.IsNullOrWhiteSpace(request.Service) || string.IsNullOrWhiteSpace(request.Purpose))
        {
            return await RefuseAsync(request, BrokerRefusal.Malformed, "agent, service and purpose are required", ct).ConfigureAwait(false);
        }

        if (await IsFrozenAsync(request.AgentId, ct).ConfigureAwait(false) is { } frozen)
        {
            return await RefuseAsync(request, frozen, frozen == BrokerRefusal.KillSwitch ? "the kill switch froze the agent" : "the kill switch state could not be read", ct).ConfigureAwait(false);
        }

        if (agents.IsQuarantined(request.AgentId) || agents.TaintFor(request.AgentId).State == TaintState.Hard)
        {
            return await RefuseAsync(request, BrokerRefusal.AgentRestricted, "the agent is quarantined or its session is hard-tainted", ct).ConfigureAwait(false);
        }

        var limits = options.Limits;
        var ttl = request.Ttl ?? limits.DefaultLease;
        if (ttl <= TimeSpan.Zero)
        {
            return await RefuseAsync(request, BrokerRefusal.Malformed, "the ttl must be positive", ct).ConfigureAwait(false);
        }

        if (ttl > limits.MaxLease)
        {
            return await RefuseAsync(request, BrokerRefusal.TtlAboveCeiling, string.Create(CultureInfo.InvariantCulture, $"the ttl is above the ceiling of {limits.MaxLease.TotalMinutes:0} minutes"), ct).ConfigureAwait(false);
        }

        if (request.Service.StartsWith("owner", StringComparison.OrdinalIgnoreCase))
        {
            return await RefuseAsync(request, BrokerRefusal.OwnerClassCredential, "owner-class credentials are never leased to an agent", ct).ConfigureAwait(false);
        }

        if (request.Kind == BrokerLeaseKind.GitHubRepositoryToken && ValidateRepository(request) is { } wide)
        {
            return await RefuseAsync(request, wide.Reason, wide.Detail, ct).ConfigureAwait(false);
        }

        var grant = await grants.GetGrantAsync(request.AgentId, request.Service, ct).ConfigureAwait(false);
        if (grant is null)
        {
            return await RefuseAsync(request, BrokerRefusal.NoGrant, "the agent has no grant for the service", ct).ConfigureAwait(false);
        }

        if (grant.CredentialKind == CredentialKind.Owner)
        {
            return await RefuseAsync(request, BrokerRefusal.OwnerClassCredential, "owner-class credentials are never leased to an agent", ct).ConfigureAwait(false);
        }

        if (ValidateAgainstGrant(request, grant) is { } over)
        {
            return await RefuseAsync(request, over.Reason, over.Detail, ct).ConfigureAwait(false);
        }

        if (await directory.FindCredentialAsync(request.AgentId, request.Service, ct).ConfigureAwait(false) is not { } credential)
        {
            return await RefuseAsync(request, BrokerRefusal.NoAccount, "no account for this agent and service; a person must create it", ct).ConfigureAwait(false);
        }

        try
        {
            if (await revocations.IsSecretRevokedAsync(credential, ct).ConfigureAwait(false))
            {
                return await RefuseAsync(request, BrokerRefusal.NotActive, "the credential was revoked", ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await RefuseAsync(request, BrokerRefusal.Unavailable, "the revocation state could not be read", ct).ConfigureAwait(false);
        }

        var now = time.GetUtcNow();
        var leaseId = new LeaseId(Guid.CreateVersion7(now));
        var expires = now + ttl;
        SecretValue? token = null;
        string target;
        string scope;
        if (request.Kind == BrokerLeaseKind.GitHubRepositoryToken)
        {
            var repository = request.Repositories[0];
            try
            {
                var minted = await tokens.MintInstallationTokenAsync(request.AgentId, grant.InstallationId, [repository], request.Permissions, ttl, ct).ConfigureAwait(false);
                token = SecretValue.FromText(minted.Token);
                if (minted.ExpiresAt < expires)
                {
                    expires = minted.ExpiresAt;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                token?.Dispose();
                return await RefuseAsync(request, e is PartUnavailableException ? BrokerRefusal.Unavailable : BrokerRefusal.MintFailed, "the token could not be minted (" + e.GetType().Name + ")", ct).ConfigureAwait(false);
            }

            if (expires <= now)
            {
                token.Dispose();
                return await RefuseAsync(request, BrokerRefusal.MintFailed, "the minted token is already expired", ct).ConfigureAwait(false);
            }

            target = repository;
            scope = _gitHubScope + repository;
        }
        else
        {
            target = request.Service + "/" + leaseId.Value.ToString("N");
            scope = _cookieScope + target;
        }

        try
        {
            await audit.WriteAsync(BrokerAuditor.Issued, w =>
            {
                w.WriteString("agent", request.AgentId);
                w.WriteString("service", request.Service);
                w.WriteString("purpose", request.Purpose);
                w.WriteString("kind", request.Kind.ToString());
                w.WriteString("target", target);
                w.WriteString("lease", leaseId.Value.ToString());
                w.WriteString("credential", credential.Value.ToString());
                w.WriteString("expires", expires.ToString("O", CultureInfo.InvariantCulture));
            }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            token?.Dispose();
            return new LeaseRefused(BrokerRefusal.AuditFailed, "the audit entry could not be written; nothing was leased");
        }

        CredentialLease? stored;
        try
        {
            stored = await leases.IssueAsync(leaseId, request.AgentId, credential, scope, expires, null, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            token?.Dispose();
            return await RefuseAsync(request, BrokerRefusal.Unavailable, "the lease store is unavailable", ct).ConfigureAwait(false);
        }

        if (stored is null)
        {
            token?.Dispose();
            return await RefuseAsync(request, BrokerRefusal.Unavailable, "the lease store refused the lease", ct).ConfigureAwait(false);
        }

        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnIssuedAsync(stored, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // An observer never changes the lease.
            }
        }

        return new LeaseGranted(new BrokerLease(stored.Id, stored.AgentId, stored.CredentialId, request.Kind, target, stored.IssuedAt, stored.ExpiresAt), token);
    }

    /// <inheritdoc />
    public async Task<LeaseCheck> CheckAsync(string agentId, LeaseId lease, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        if (await IsFrozenAsync(agentId, ct).ConfigureAwait(false) is { } frozen)
        {
            return new LeaseCheck(null, frozen);
        }

        CredentialLease? found;
        try
        {
            found = await leases.GetAsync(lease, agentId, ct).ConfigureAwait(false);
            if (found is not null
                && (await revocations.IsLeaseRevokedAsync(lease, ct).ConfigureAwait(false)
                    || await revocations.IsSecretRevokedAsync(found.CredentialId, ct).ConfigureAwait(false)))
            {
                return new LeaseCheck(null, BrokerRefusal.NotActive);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new LeaseCheck(null, BrokerRefusal.Unavailable);
        }

        if (found is null || !found.IsActive(time.GetUtcNow()) || !string.Equals(found.AgentId, agentId, StringComparison.Ordinal))
        {
            return new LeaseCheck(null, BrokerRefusal.NotActive);
        }

        BrokerLeaseKind kind;
        string target;
        if (found.Scope.StartsWith(_gitHubScope, StringComparison.Ordinal))
        {
            kind = BrokerLeaseKind.GitHubRepositoryToken;
            target = found.Scope[_gitHubScope.Length..];
        }
        else if (found.Scope.StartsWith(_cookieScope, StringComparison.Ordinal))
        {
            kind = BrokerLeaseKind.InjectedCookie;
            target = found.Scope[_cookieScope.Length..];
        }
        else
        {
            // Not a broker lease. The broker does not vouch for it.
            return new LeaseCheck(null, BrokerRefusal.NotActive);
        }

        return new LeaseCheck(new BrokerLease(found.Id, found.AgentId, found.CredentialId, kind, target, found.IssuedAt, found.ExpiresAt), null);
    }

    /// <inheritdoc />
    public async Task RevokeLeaseAsync(string agentId, LeaseId lease, string reason, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        await revocations.RevokeLeaseAsync(lease, ct).ConfigureAwait(false);
        await audit.TryWriteAsync(BrokerAuditor.Revoked, w =>
        {
            w.WriteString("scope", "lease");
            w.WriteString("agent", agentId);
            w.WriteString("lease", lease.Value.ToString());
            w.WriteString("reason", reason);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task RevokeAgentAsync(string agentId, string reason, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        return RevokeScopeAsync(new AgentRevocation(agentId), "agent", agentId, reason, ct);
    }

    /// <inheritdoc />
    public async Task RevokeSecretAsync(CredentialId credential, string reason, CancellationToken ct = default)
    {
        await revocations.RevokeSecretAsync(credential, ct).ConfigureAwait(false);
        await audit.TryWriteAsync(BrokerAuditor.Revoked, w =>
        {
            w.WriteString("scope", "secret");
            w.WriteString("credential", credential.Value.ToString());
            w.WriteString("reason", reason);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task RevokeAllAsync(string reason, CancellationToken ct = default) =>
        RevokeScopeAsync(new GlobalRevocation(), "global", null, reason, ct);

    private async Task RevokeScopeAsync(RevocationScope scope, string name, string? agentId, string reason, CancellationToken ct)
    {
        await leases.RevokeAsync(scope, ct).ConfigureAwait(false);
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnRevokedAsync(scope, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // An observer never undoes a revocation.
            }
        }

        await audit.TryWriteAsync(BrokerAuditor.Revoked, w =>
        {
            w.WriteString("scope", name);
            if (agentId is not null)
            {
                w.WriteString("agent", agentId);
            }

            w.WriteString("reason", reason);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>The kill-switch check every call starts with. Returns the refusal when the agent is frozen or the state cannot be read.</summary>
    private async Task<BrokerRefusal?> IsFrozenAsync(string agentId, CancellationToken ct)
    {
        bool frozen;
        try
        {
            frozen = await killSwitch.IsFrozenAsync(agentId, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return BrokerRefusal.Unavailable;
        }

        if (!frozen)
        {
            return null;
        }

        // The kill switch revokes all of the agent's leases in one step, here at the first call that sees it.
        try
        {
            await RevokeAgentAsync(agentId, "kill switch", ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The call is refused either way.
        }

        return BrokerRefusal.KillSwitch;
    }

    private static (BrokerRefusal Reason, string Detail)? ValidateRepository(BrokerLeaseRequest request)
    {
        var repositories = request.Repositories;
        if (repositories is null || repositories.Count == 0)
        {
            return (BrokerRefusal.RepositoryNotSingle, "name exactly one repository");
        }

        if (repositories.Count > 1)
        {
            return (BrokerRefusal.MultipleRepositories, "a lease covers exactly one repository");
        }

        var name = repositories[0];
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || !RepositoryName().IsMatch(name))
        {
            return (BrokerRefusal.RepositoryNotSingle, "the repository must be one bare name, with no wildcard or owner");
        }

        if (request.Permissions is null || request.Permissions.Count == 0)
        {
            return (BrokerRefusal.Malformed, "name the permissions; an empty set would mean everything");
        }

        return null;
    }

    private static (BrokerRefusal Reason, string Detail)? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant)
    {
        if (request.Kind == BrokerLeaseKind.InjectedCookie)
        {
            if (request.Repositories is { Count: > 0 })
            {
                return (BrokerRefusal.Malformed, "a cookie lease names no repository");
            }

            return grant.CredentialKind == CredentialKind.Cookie ? null : (BrokerRefusal.ExceedsGrant, "the grant is not a cookie credential");
        }

        if (grant.CredentialKind != CredentialKind.AppKey)
        {
            return (BrokerRefusal.ExceedsGrant, "the grant is not a GitHub App credential");
        }

        if (!grant.Repositories.Contains(request.Repositories[0], StringComparer.OrdinalIgnoreCase))
        {
            return (BrokerRefusal.ExceedsGrant, "the repository is not in the agent's grant");
        }

        foreach (var (permission, level) in request.Permissions)
        {
            if (!grant.Permissions.TryGetValue(permission, out var allowed) || Rank(level) is not { } asked || Rank(allowed) is not { } ceiling || asked > ceiling)
            {
                return (BrokerRefusal.ExceedsGrant, "a permission is beyond the agent's grant");
            }
        }

        return null;
    }

    private static int? Rank(string level) => level.ToLowerInvariant() switch
    {
        "read" => 1,
        "write" => 2,
        "admin" => 3,
        _ => null,
    };

    private async Task<LeaseOutcome> RefuseAsync(BrokerLeaseRequest request, BrokerRefusal reason, string detail, CancellationToken ct)
    {
        await audit.TryWriteAsync(BrokerAuditor.Refused, w =>
        {
            w.WriteString("agent", request.AgentId);
            w.WriteString("service", request.Service);
            w.WriteString("kind", request.Kind.ToString());
            w.WriteString("reason", reason.ToString());
            w.WriteString("detail", detail);
        }, ct).ConfigureAwait(false);
        return new LeaseRefused(reason, detail);
    }

    private async Task AuditClampsOnceAsync(CancellationToken ct)
    {
        var clamps = options.Clamps;
        if (clamps.Count == 0 || Interlocked.Exchange(ref _clampsAudited, 1) != 0)
        {
            return;
        }

        await audit.TryWriteAsync(BrokerAuditor.SettingClamped, w =>
        {
            w.WriteStartArray("clamps");
            foreach (var clamp in clamps)
            {
                w.WriteStringValue(clamp);
            }

            w.WriteEndArray();
        }, ct).ConfigureAwait(false);
    }
}
