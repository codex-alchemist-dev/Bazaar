using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Server.Identity.Leases;

/// <summary>What the owner approval queue says about one Tier 2 lease request.</summary>
public abstract record OwnerApprovalState;

/// <summary>The request is filed and waits for the owner. <see cref="ApprovalId"/> is the stored approval's id.</summary>
public sealed record OwnerApprovalPending(Guid ApprovalId) : OwnerApprovalState;

/// <summary>The owner approved this exact request and the approval is unexpired and not yet used.</summary>
public sealed record OwnerApprovalGranted(Guid ApprovalId) : OwnerApprovalState;

/// <summary>No lease may follow: the owner denied it, the queue is unavailable, or the request cap is spent.</summary>
public sealed record OwnerApprovalRefused(string Reason) : OwnerApprovalState;

/// <summary>
/// Files Tier 2 lease requests with the owner through <see cref="IOwnerApprovalEnqueuer"/> and reads the owner's answer back from
/// <see cref="IApprovalStore"/> (doc 14, "Access flow" step 4; doc 15, "Enqueue entry point"). Both ports are resolved lazily, so a host
/// with no approval store makes every Tier 2 request fail closed instead of making the whole Identity Service unresolvable.
/// </summary>
/// <remarks>
/// The enqueuer is idempotent on its action key and never reopens a decided or expired approval. A lease approval is single use, so the
/// key carries a generation number: generation 0 is the first request, and once its approval is used, denied-terminal or expired the next
/// generation files a fresh one. The key is a hash of agent, service, action and purpose, so a changed purpose is a different request that
/// the owner approves separately; there is no blanket "always allow". The purpose is agent text, so it is quoted on the card and stripped of
/// control characters.
/// </remarks>
public sealed class OwnerApprovalFiler
{
    /// <summary>The tool name the approval records.</summary>
    public const string ToolName = "identity.lease";

    private const int _maxGenerations = 32;
    private const int _maxPurposeChars = 400;

    private readonly Func<IOwnerApprovalEnqueuer?> _enqueuer;
    private readonly Func<IApprovalStore?> _store;
    private readonly ICredentialLeaseStore _leases;
    private readonly TimeProvider _time;

    /// <summary>Creates the queue. The delegates run on every call; a null result means the port is not wired and the call fails closed.</summary>
    public OwnerApprovalFiler(
        Func<IOwnerApprovalEnqueuer?> enqueuer,
        Func<IApprovalStore?> store,
        ICredentialLeaseStore leases,
        TimeProvider time)
    {
        _enqueuer = enqueuer ?? throw new ArgumentNullException(nameof(enqueuer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _leases = leases ?? throw new ArgumentNullException(nameof(leases));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>Files the request (or finds its stored approval) and reports where the owner's decision stands.</summary>
    public async Task<OwnerApprovalState> ResolveAsync(AccessRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            if (_enqueuer() is not { } enqueuer || _store() is not { } store)
            {
                return new OwnerApprovalRefused("No owner approval queue is configured; Tier 2 access fails closed.");
            }

            var baseKey = BaseKey(request);
            var summary = Summary(request);
            for (var generation = 0; generation < _maxGenerations; generation++)
            {
                var approvalId = await enqueuer
                    .EnqueueAsync(new OwnerApprovalEnqueueRequest(request.AgentId, ToolName, $"{baseKey}.{generation}", summary), ct)
                    .ConfigureAwait(false);
                if (await _leases.IsApprovalUsedAsync(approvalId, ct).ConfigureAwait(false))
                {
                    continue;
                }

                var row = await store.GetAsync(approvalId, ct).ConfigureAwait(false);
                if (row is null)
                {
                    return new OwnerApprovalRefused("The approval was filed but cannot be read back; no lease was issued.");
                }

                var live = row.ExpiresAt > _time.GetUtcNow();
                switch (row.Status)
                {
                    case ApprovalStatus.Pending when live:
                        return new OwnerApprovalPending(approvalId);
                    case ApprovalStatus.Approved when live:
                        return new OwnerApprovalGranted(approvalId);
                    case ApprovalStatus.Denied:
                        return new OwnerApprovalRefused("The owner denied this request.");
                    default:
                        // Expired, consumed, or a pending or approved row past its expiry: it can never be reused, so file the next one.
                        continue;
                }
            }

            return new OwnerApprovalRefused("Too many earlier approvals for this request; no lease was issued.");
        }
        catch (OwnerApprovalRateLimitedException)
        {
            return new OwnerApprovalRefused("This agent has used its hourly approval request cap; try again later.");
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new OwnerApprovalRefused("The owner approval queue is unavailable; no lease was issued.");
        }
    }

    private static string BaseKey(AccessRequest request)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\0', "bazaar.identity-lease.v1", request.AgentId, request.Service, request.Action, request.Purpose)));
        return "lease." + Convert.ToHexStringLower(digest.AsSpan(0, 16));
    }

    private static string Summary(AccessRequest request)
    {
        var text = $"Agent {Clean(request.AgentId, 64)} asks for a {Clean(request.Service, 64)} credential lease to "
            + $"{Clean(request.Action, 64)}. Purpose, quoted from the agent: \"{Clean(request.Purpose, _maxPurposeChars)}\"";
        return text.Length <= OwnerApprovalEnqueueRequest.MaxSummaryLength ? text : text[..OwnerApprovalEnqueueRequest.MaxSummaryLength];
    }

    private static string Clean(string value, int max)
    {
        var builder = new StringBuilder(Math.Min(value.Length, max));
        foreach (var c in value)
        {
            if (builder.Length >= max)
            {
                break;
            }

            builder.Append(char.IsControl(c) || c == '"' ? ' ' : c);
        }

        return builder.ToString().Trim();
    }
}
