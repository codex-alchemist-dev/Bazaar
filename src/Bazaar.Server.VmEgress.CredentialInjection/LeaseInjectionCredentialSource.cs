using System.Text;
using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;

namespace Bazaar.Server.VmEgress.CredentialInjection;

/// <summary>
/// Turns an agent's active <see cref="BrokerLeaseKind.InjectedHeader"/> leases into credentials the egress proxy may inject (doc 14
/// "Injection beyond cookies", PROPOSED). For each active lease it asks the broker to re-check the lease (kill switch and revocation),
/// stops when the agent's session is hard-tainted, then reads the value from the secret store as the host component
/// <see cref="Component"/> for the purpose <see cref="PurposeValue"/>. The value is held as text only for the one request and never logged.
/// A store that cannot answer, or a lease whose secret is missing, throws: the proxy then refuses the request instead of sending it bare.
/// With no injection lease the answer is empty and the request passes untouched. The parts are looked up when used, not when the
/// source is built: the broker depends on the kill switch, which closes the egress proxies, which hold the injection filter, so
/// resolving the broker at construction would be a dependency cycle at host start.
/// </summary>
public sealed class LeaseInjectionCredentialSource(
    Func<ICredentialLeaseStore?> leaseStore,
    Func<ICredentialBroker?> brokerSource,
    Func<ISecretStore?> secretSource,
    Func<IEgressRequestTaintSource?> taintSource,
    TimeProvider time) : IHostScopedCredentialSource
{
    /// <summary>The host component name the secret grant is bound to.</summary>
    public const string Component = "vm-egress-injection";

    /// <summary>The purpose recorded on every secret read.</summary>
    public const string PurposeValue = "egress.inject";

    /// <summary>The secret name for a credential: the same <c>credential.&lt;id N&gt;</c> convention the lease matcher uses.</summary>
    public static SecretName NameFor(CredentialId id) => new("credential." + id.Value.ToString("N"));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct) => ResolveAsync(agentId, null, ct);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsForHostAsync(string agentId, string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return ResolveAsync(agentId, host, ct);
    }

    /// <inheritdoc />
    public async ValueTask<string?> FindLeaseIdAsync(string agentId, string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var mine = await ActiveForAsync(agentId, host, ct).ConfigureAwait(false);
        return mine.Count == 0 ? null : mine[0].Lease.Id.Value.ToString("N");
    }

    private async ValueTask<List<(CredentialLease Lease, InjectedHeaderLease Shape)>> ActiveForAsync(string agentId, string? host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        var mine = new List<(CredentialLease Lease, InjectedHeaderLease Shape)>();
        var leases = leaseStore();
        if (leases is null)
        {
            return mine;
        }

        const string prefix = "header-ref:";
        foreach (var lease in await leases.ListActiveAsync(agentId, ct).ConfigureAwait(false))
        {
            if (lease.IsActive(time.GetUtcNow()) && lease.Scope.StartsWith(prefix, StringComparison.Ordinal)
                && InjectedHeaderLease.TryDecode(lease.Scope[prefix.Length..], out _) is { } shape
                && (host is null || shape.Hosts.Contains(host, StringComparer.Ordinal)))
            {
                mine.Add((lease, shape));
            }
        }

        return mine;
    }

    private async ValueTask<IReadOnlyList<ResolvedInjection>> ResolveAsync(string agentId, string? host, CancellationToken ct)
    {
        var mine = await ActiveForAsync(agentId, host, ct).ConfigureAwait(false);

        if (mine.Count == 0)
        {
            return [];
        }

        // Anything below needs the full chain. A missing part is a refusal, not a bare request.
        var broker = brokerSource();
        var secrets = secretSource();
        var taint = taintSource();
        if (broker is null || secrets is null || taint is null)
        {
            throw new InvalidOperationException("Injection leases exist but the broker, secret store or taint reader is not available.");
        }

        if (await taint.IsHardTaintedAsync(agentId, ct).ConfigureAwait(false))
        {
            return [];
        }

        var agent = new AgentId(agentId);
        var result = new List<ResolvedInjection>(mine.Count);
        foreach (var (lease, shape) in mine)
        {
            if (!(await broker.CheckAsync(agentId, lease.Id, ct).ConfigureAwait(false)).IsValid)
            {
                continue;
            }

            using var secret = await secrets.GetAsync(new HostCaller(Component), SecretScope.ForAgent(agent), NameFor(lease.CredentialId), new SecretPurpose(PurposeValue), ct).ConfigureAwait(false);
            result.Add(new ResolvedInjection(lease.Id.Value.ToString("N"), ToShape(shape.Shape), shape.Name, shape.Hosts, Encoding.UTF8.GetString(secret.Bytes)));
        }

        return result;
    }

    private static InjectionShape ToShape(string shape) => shape switch
    {
        InjectedHeaderLease.Bearer => InjectionShape.Bearer,
        InjectedHeaderLease.ApiKey => InjectionShape.ApiKeyHeader,
        InjectedHeaderLease.Basic => InjectionShape.Basic,
        InjectedHeaderLease.Cookie => InjectionShape.Cookie,
        _ => throw new InvalidOperationException("Unknown injection shape."),
    };
}
