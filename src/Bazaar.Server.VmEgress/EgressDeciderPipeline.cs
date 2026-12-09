using System.Security.Cryptography;
using System.Text;
using Cdax.Settings;

namespace Bazaar.Server.VmEgress;

/// <summary>The pipeline's verdict on one request. <see cref="Reason"/> is one of <see cref="EgressDecisionReasons"/>.</summary>
/// <param name="Allowed">True only after an explicit allow.</param>
/// <param name="Reason">The audit reason code.</param>
/// <param name="Digest">Short digest of the request, for the audit row. Never contains the path.</param>
public readonly record struct EgressVerdict(bool Allowed, string Reason, string Digest);

/// <summary>
/// Runs the egress decider for one request that already passed the static allowlist (doc 16 WP9, PROPOSED). Fail closed throughout:
/// the only way to get <c>Allowed = true</c> is a decider that returns <see cref="EgressDecision.Allow"/> (or a hold that the owner
/// approved) before the timer runs out. A missing decider, a missing or failing taint reader, an exception, an unknown enum value, a
/// timeout, a failing approval gate and cancellation of the wait all give a refusal. It never throws except for the caller's own
/// cancellation. Taint can only make it stricter: a hold under hard taint is an immediate deny.
/// </summary>
public sealed class EgressDeciderPipeline(
    IEgressDecider? decider,
    IEgressRequestTaintSource? taint,
    IEgressApprovalGate? gate,
    VmEgressOptions options,
    TimeProvider time,
    ISettingStore? settings = null,
    IEgressApprovalTierSource? tiers = null,
    IHostScopedCredentialSource? leases = null)
{
    /// <summary>Decides one request. Never throws for a decider fault; throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.</summary>
    public async ValueTask<EgressVerdict> EvaluateAsync(string agentId, string host, int port, string? method, string? pathAndQuery, string? leaseId, CancellationToken ct)
    {
        var digest = Digest(agentId, host, port, method, pathAndQuery);
        if (decider is null)
        {
            return new(false, EgressDecisionReasons.NoDecider, digest);
        }

        if (taint is null)
        {
            return new(false, EgressDecisionReasons.DeciderFault, digest);
        }

        var timeout = await TimeoutAsync(ct).ConfigureAwait(false);
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            // One timer covers the taint read and the decision. A decider that ignores its token is still abandoned at the timer.
            var (decision, hard) = await AskAsync(decider, taint, leases, agentId, host, port, method, pathAndQuery, leaseId, work.Token)
                .WaitAsync(timeout, time, ct).ConfigureAwait(false);
            switch (decision)
            {
                case EgressDecision.Allow:
                    return new(true, EgressDecisionReasons.Allowed, digest);
                case EgressDecision.Deny:
                    return new(false, EgressDecisionReasons.DeniedByDecider, digest);
                case EgressDecision.Hold:
                    return hard
                        ? new(false, EgressDecisionReasons.DeniedByDecider, digest)
                        : await HoldAsync(agentId, host, port, digest, ct).ConfigureAwait(false);
                default:
                    return new(false, EgressDecisionReasons.DeciderFault, digest);
            }
        }
        catch (TimeoutException)
        {
            return new(false, EgressDecisionReasons.DeciderTimeout, digest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Any other failure is a refusal. The exception text is not kept: it can carry store or path detail.
            return new(false, EgressDecisionReasons.DeciderFault, digest);
        }
        finally
        {
            await work.CancelAsync().ConfigureAwait(false);
        }
    }

    private static async Task<(EgressDecision Decision, bool Hard)> AskAsync(
        IEgressDecider decider, IEgressRequestTaintSource taint, IHostScopedCredentialSource? leases, string agentId, string host, int port, string? method, string? path, string? leaseId, CancellationToken ct)
    {
        var hard = await taint.IsHardTaintedAsync(agentId, ct).ConfigureAwait(false);
        // The lease the request would use, found without reading any secret. A failing lookup is a fault, so the request is refused.
        leaseId ??= leases is null ? null : await leases.FindLeaseIdAsync(agentId, host, ct).ConfigureAwait(false);
        var request = new EgressDecisionRequest(agentId, host, port, host, method, path, hard, leaseId);
        return (await decider.DecideAsync(request, ct).ConfigureAwait(false), hard);
    }

    private async ValueTask<EgressVerdict> HoldAsync(string agentId, string host, int port, string digest, CancellationToken ct)
    {
        if (gate is null)
        {
            return new(false, EgressDecisionReasons.DeciderFault, digest);
        }

        // The exact request, never a broader rule: one destination, one port.
        IReadOnlyList<string> additions = [host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        var tier = tiers is null ? VmEgressOptions.ApprovalTierFloor : await tiers.GetApprovalTierAsync(ct).ConfigureAwait(false);
        var deadline = time.GetUtcNow() + options.DeciderHoldTimeout;
        while (true)
        {
            var state = await gate.RequestGrowthAsync(agentId, additions, Math.Max(tier, VmEgressOptions.ApprovalTierFloor), ct).ConfigureAwait(false);
            switch (state)
            {
                case EgressApprovalState.Approved:
                    return new(true, EgressDecisionReasons.Allowed, digest);
                case EgressApprovalState.Pending:
                    break;
                default:
                    return new(false, EgressDecisionReasons.DeniedByDecider, digest);
            }

            var left = deadline - time.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                return new(false, EgressDecisionReasons.HoldExpired, digest);
            }

            await Task.Delay(left < options.DeciderHoldPoll ? left : options.DeciderHoldPoll, time, ct).ConfigureAwait(false);
        }
    }

    private async ValueTask<TimeSpan> TimeoutAsync(CancellationToken ct)
    {
        var configured = options.DeciderTimeout;
        if (settings is null)
        {
            return configured;
        }

        try
        {
            var seconds = await settings.GetAsync(VmEgressSettings.DeciderTimeoutSeconds, cancellationToken: ct).ConfigureAwait(false);
            return seconds is >= VmEgressSettings.DeciderTimeoutMinSeconds and <= VmEgressSettings.DeciderTimeoutMaxSeconds ? TimeSpan.FromSeconds(seconds) : configured;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return configured;
        }
    }

    private static string Digest(string agentId, string host, int port, string? method, string? path)
    {
        var text = string.Join('\n', agentId, host, port.ToString(System.Globalization.CultureInfo.InvariantCulture), method ?? "", path ?? "");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8).ToLowerInvariant();
    }
}

/// <summary>The shipped decider: the static allowlist already decided, so it allows. A real decider replaces it and may only tighten.</summary>
internal sealed class AllowlistFloorEgressDecider : IEgressDecider
{
    public ValueTask<EgressDecision> DecideAsync(EgressDecisionRequest request, CancellationToken ct) => ValueTask.FromResult(EgressDecision.Allow);
}

/// <summary>Default taint source until a real one is registered. It throws, so every decision is refused (fail closed).</summary>
internal sealed class UnavailableEgressTaintSource : IEgressRequestTaintSource
{
    public ValueTask<bool> IsHardTaintedAsync(string agentId, CancellationToken ct) =>
        throw new InvalidOperationException("No session taint reader is registered for egress decisions.");
}
