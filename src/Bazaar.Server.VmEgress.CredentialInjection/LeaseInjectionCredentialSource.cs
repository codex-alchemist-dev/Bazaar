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
/// With no injection lease the answer is empty and the request passes untouched.
/// </summary>
public sealed class LeaseInjectionCredentialSource(
    ICredentialLeaseStore? leases,
    ICredentialBroker? broker,
    ISecretStore? secrets,
    IEgressRequestTaintSource? taint,
    TimeProvider time) : IProxyCredentialSource
{
    /// <summary>The host component name the secret grant is bound to.</summary>
    public const string Component = "vm-egress-injection";

    /// <summary>The purpose recorded on every secret read.</summary>
    public const string PurposeValue = "egress.inject";

    /// <summary>The secret name for a credential: the same <c>credential.&lt;id N&gt;</c> convention the lease matcher uses.</summary>
    public static SecretName NameFor(CredentialId id) => new("credential." + id.Value.ToString("N"));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        if (leases is null)
        {
            return [];
        }

        var active = await leases.ListActiveAsync(agentId, ct).ConfigureAwait(false);
        var mine = new List<(CredentialLease Lease, InjectedHeaderLease Shape)>();
        const string prefix = "header-ref:";
        foreach (var lease in active)
        {
            if (lease.IsActive(time.GetUtcNow()) && lease.Scope.StartsWith(prefix, StringComparison.Ordinal)
                && InjectedHeaderLease.TryDecode(lease.Scope[prefix.Length..], out _) is { } shape)
            {
                mine.Add((lease, shape));
            }
        }

        if (mine.Count == 0)
        {
            return [];
        }

        // Anything below needs the full chain. A missing part is a refusal, not a bare request.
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
