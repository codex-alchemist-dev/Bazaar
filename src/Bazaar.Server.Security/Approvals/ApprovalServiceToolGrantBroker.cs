using Bazaar.Server.Security.Policy;

namespace Bazaar.Server.Security.Approvals;

/// <summary>
/// <see cref="IToolGrantBroker"/> over <see cref="ApprovalService"/> (doc 15). The lookup only narrows the candidate row; the grant
/// that comes back is the one <see cref="ApprovalService.VerifyGrantAsync"/> verified against the call.
/// </summary>
public sealed class ApprovalServiceToolGrantBroker(ApprovalService service, IApprovalGrantLookup lookup) : IToolGrantBroker
{
    private readonly ApprovalService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly IApprovalGrantLookup _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));

    /// <inheritdoc />
    public async ValueTask<VerifiedApproval?> FindGrantAsync(DispatchContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryHash(context, out var hash))
        {
            return null;
        }

        var row = await _lookup.FindAsync(context.AgentId, context.Tool, hash, ApprovalStatus.Approved, context.Now, ct).ConfigureAwait(false);
        return row is null ? null : await _service.VerifyGrantAsync(row.Id, context, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<Guid?> FileAsync(DispatchContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryHash(context, out var hash))
        {
            return null;
        }

        var existing = await _lookup.FindAsync(context.AgentId, context.Tool, hash, ApprovalStatus.Pending, context.Now, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.Id;
        }

        var result = await _service.RequestAsync(context, ct).ConfigureAwait(false);
        return result.Outcome == ApprovalService.RequestOutcome.Created ? result.Request?.Id : null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> ConsumeAsync(Guid approvalId, DateTimeOffset now, CancellationToken ct = default) =>
        await _service.ConsumeAsync(approvalId, now, ct).ConfigureAwait(false);

    private static bool TryHash(DispatchContext context, out byte[] hash)
    {
        try
        {
            hash = DispatchHash.Compute(context);
            return true;
        }
        catch (ArgumentException)
        {
            hash = [];
            return false;
        }
    }
}
