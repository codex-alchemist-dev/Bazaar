using System.Net;
using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The egress start guard (doc 16 WP9): a VM does not start until egress is in force for it. A backend that says its VMs have no network
/// path by construction (<see cref="IVmNetworkIsolation"/>) is allowed without a policy call. Every other VM needs
/// <see cref="IEgressPolicy.InitialiseAsync"/> to report applied. Any other outcome, a missing proxy address or a failure refuses the start
/// with a fixed, safe reason, so the VM stays down (fail closed).
/// </summary>
public sealed class EgressStartGuard : IVmStartGuard
{
    private const string _noProxyReason = "No egress proxy address is configured, so egress cannot be enforced for this VM.";
    private const string _blockedReason = "Egress is blocked for this agent (kill switch).";
    private const string _approvalPendingReason = "Egress for this VM waits for the owner to approve its destinations.";
    private const string _approvalDeniedReason = "The owner did not approve the egress destinations for this VM.";
    private const string _invalidReason = "The egress rules for this VM are invalid, so egress cannot be enforced.";

    private readonly IEgressPolicy _policy;
    private readonly VmEgressOptions _options;
    private readonly Dictionary<string, IVmNetworkIsolation> _isolation = new(StringComparer.Ordinal);

    /// <summary>Creates the guard.</summary>
    /// <exception cref="InvalidOperationException">Two network isolation providers answer for the same backend key.</exception>
    public EgressStartGuard(IEgressPolicy policy, VmEgressOptions options, IEnumerable<IVmNetworkIsolation> isolation)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(isolation);
        _policy = policy;
        _options = options;
        foreach (var provider in isolation)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.BackendKey);
            if (!_isolation.TryAdd(provider.BackendKey, provider))
            {
                throw new InvalidOperationException($"More than one VM network isolation provider is registered for backend '{provider.BackendKey}'.");
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A throw from a provider or from the policy is refused with the exception's type name only. The message is never shown, since it can
    /// carry host detail. Cancellation of <paramref name="ct"/> propagates, so a cancelled start leaves the VM down.
    /// </remarks>
    public async ValueTask<string?> CheckAsync(VmStartContext vm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vm);

        if (vm.Backend is { } backend && _isolation.TryGetValue(backend, out var isolation))
        {
            bool isolated;
            try
            {
                isolated = await isolation.IsIsolatedByConstructionAsync(vm, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return $"Network isolation could not be confirmed for this VM ({ex.GetType().Name}).";
            }

            if (isolated)
            {
                return null;
            }
        }

        if (!IPAddress.TryParse(_options.ProxyAddress, out var proxyAddress))
        {
            return _noProxyReason;
        }

        try
        {
            var result = await _policy.InitialiseAsync(vm.AgentId.ToString("D"), proxyAddress, _options.ProxyPort, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                EgressApplyOutcome.Applied => null,
                EgressApplyOutcome.Blocked => _blockedReason,
                EgressApplyOutcome.ApprovalPending => _approvalPendingReason,
                EgressApplyOutcome.ApprovalDenied => _approvalDeniedReason,
                EgressApplyOutcome.Invalid => _invalidReason,
                _ => $"Egress could not be enforced for this VM ({result.Outcome}).",
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Egress could not be enforced for this VM ({ex.GetType().Name}).";
        }
    }
}
