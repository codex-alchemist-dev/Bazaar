using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>Outcome of <see cref="GrantApprovalService.RequestAsync"/>.</summary>
public enum GrantRequestOutcome
{
    /// <summary>A pending owner approval was filed.</summary>
    Filed,

    /// <summary>The request failed the writer's validation (owner-class kind, bad repository or permission level, bad detail). Nothing was filed.</summary>
    Invalid,

    /// <summary>The request carries a grant detail that no installed module serves (for example WAG detail with no WAG module). Nothing was filed.</summary>
    DetailUnsupported,

    /// <summary>The approvals service refused to file (rate limit or unhashable arguments). Nothing was filed.</summary>
    NotFiled,
}

/// <summary>Result of filing a grant request.</summary>
public sealed record GrantRequestResult(GrantRequestOutcome Outcome, Guid? ApprovalId = null, DateTimeOffset? ExpiresAt = null, string? Detail = null);

/// <summary>Outcome of <see cref="GrantApprovalService.ApplyAsync"/>. Only <see cref="Granted"/> wrote a row.</summary>
public enum GrantApplyOutcome
{
    /// <summary>The approval verified, was consumed, and the grant was written.</summary>
    Granted,

    /// <summary>The request failed validation. Nothing was consumed or written.</summary>
    Invalid,

    /// <summary>The request carries a grant detail that no installed module serves. Nothing was consumed or written.</summary>
    DetailUnsupported,

    /// <summary>No such approval.</summary>
    NotFound,

    /// <summary>The approval is not an approved one (pending, denied).</summary>
    NotApproved,

    /// <summary>The approval is past its expiry.</summary>
    Expired,

    /// <summary>The approval was already used, by a grant or by another action.</summary>
    AlreadyUsed,

    /// <summary>The grant asked for is not the one the owner approved (agent, tool or arguments hash differ).</summary>
    ArgumentsMismatch,

    /// <summary>The recorded decision does not verify against an enrolled, unrevoked owner device key.</summary>
    SignatureInvalid,
}

/// <summary>
/// The owner-approved grant action (doc 48 section 10, "Grant route"; capability class <c>grant-scope</c>, doc 15). It files an owner
/// approval for one exact grant, and writes the grant through <see cref="IAgentGrantAdmin"/> only after the approval verifies. The
/// writer is reachable only from here.
/// </summary>
/// <remarks>
/// Apply order: validate, load the approval, check tool, agent, arguments hash, status, expiry, then re-verify the owner's signature over
/// the stored decision against the key registry, then <see cref="ApprovalService.VerifyGrantAsync"/>, then consume the approval
/// (compare-and-set, so an approval backs at most one grant), then write. A write that fails after the consume burns the approval:
/// the owner files a new request. That is the safe direction; the approval is never left reusable. Revoking a grant only narrows
/// access, so it needs no approval; it is audited with the owner principal.
/// </remarks>
public sealed class GrantApprovalService(
    ApprovalService approvals,
    IApprovalStore store,
    IOwnerKeyRegistry keys,
    IAgentGrantAdmin writer,
    IAuditLog audit,
    TimeProvider time,
    IEnumerable<IGrantDetailWriter>? detailWriters = null)
{
    internal const string AuditActor = "credential-broker-grants";
    internal const string RevokedByOwnerKind = "credential.grant.revoked_by_owner";
    internal const string DetailFailedKind = "credential.grant.detail_failed";

    private readonly ApprovalService _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
    private readonly IApprovalStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IOwnerKeyRegistry _keys = keys ?? throw new ArgumentNullException(nameof(keys));
    private readonly IAgentGrantAdmin _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    private readonly IAuditLog _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly Dictionary<string, IGrantDetailWriter> _detailWriters = (detailWriters ?? []).ToDictionary(w => w.DetailKind, StringComparer.Ordinal);

    /// <summary>Validates the request and files an owner approval bound to its canonical arguments.</summary>
    public async Task<GrantRequestResult> RequestAsync(GrantRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Problem() is { } problem)
        {
            return new GrantRequestResult(GrantRequestOutcome.Invalid, Detail: problem);
        }

        var detailProblem = CheckDetail(request, out var unsupported);
        if (unsupported)
        {
            return new GrantRequestResult(GrantRequestOutcome.DetailUnsupported, Detail: detailProblem);
        }

        if (detailProblem is not null)
        {
            return new GrantRequestResult(GrantRequestOutcome.Invalid, Detail: detailProblem);
        }

        var result = await _approvals.RequestAsync(Context(request, _time.GetUtcNow()), ct).ConfigureAwait(false);
        return result.Outcome == ApprovalService.RequestOutcome.Created && result.Request is { } row
            ? new GrantRequestResult(GrantRequestOutcome.Filed, row.Id, row.ExpiresAt)
            : new GrantRequestResult(GrantRequestOutcome.NotFiled, Detail: result.Outcome.ToString());
    }

    /// <summary>Verifies the approval against the grant asked for, consumes it, and writes the grant.</summary>
    public async Task<GrantApplyOutcome> ApplyAsync(Guid approvalId, GrantRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (approvalId == Guid.Empty || request.Problem() is not null)
        {
            return GrantApplyOutcome.Invalid;
        }

        var detailProblem = CheckDetail(request, out var unsupported);
        if (unsupported)
        {
            return GrantApplyOutcome.DetailUnsupported;
        }

        if (detailProblem is not null)
        {
            return GrantApplyOutcome.Invalid;
        }

        var now = _time.GetUtcNow();
        var row = await _store.GetAsync(approvalId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return GrantApplyOutcome.NotFound;
        }

        var context = Context(request, now);
        byte[] hash;
        try
        {
            hash = DispatchHash.Compute(context);
        }
        catch (ArgumentException)
        {
            return GrantApplyOutcome.Invalid;
        }

        if (row.Tool != GrantRequest.ToolName || row.AgentId != request.AgentId || !row.ArgsHash.AsSpan().SequenceEqual(hash))
        {
            return GrantApplyOutcome.ArgumentsMismatch;
        }

        if (row.Status is ApprovalStatus.Consumed)
        {
            return GrantApplyOutcome.AlreadyUsed;
        }

        if (row.Status is ApprovalStatus.Expired || now >= row.ExpiresAt)
        {
            return GrantApplyOutcome.Expired;
        }

        if (row.Status != ApprovalStatus.Approved)
        {
            return GrantApplyOutcome.NotApproved;
        }

        if (!await SignatureHoldsAsync(row, ct).ConfigureAwait(false))
        {
            return GrantApplyOutcome.SignatureInvalid;
        }

        if (await _approvals.VerifyGrantAsync(approvalId, context, ct).ConfigureAwait(false) is null)
        {
            return GrantApplyOutcome.NotApproved;
        }

        // Consume before writing: the compare-and-set lets exactly one caller through, so one approval backs one grant.
        if (!await _approvals.ConsumeAsync(approvalId, now, ct).ConfigureAwait(false))
        {
            return GrantApplyOutcome.AlreadyUsed;
        }

        var grantId = await _writer.GrantAsync(request.AgentId, request.Service, request.ToGrant(), approvalId, ct).ConfigureAwait(false);
        if (request.Detail is { } detail)
        {
            await SaveDetailOrRetireAsync(request, detail, grantId, approvalId, ct).ConfigureAwait(false);
        }

        return GrantApplyOutcome.Granted;
    }

    // Atomic-or-nothing, by compensation: the base row and the detail live in two stores, so there is no shared transaction. If the detail write
    // fails, the base grant just written is retired (no active base row without its detail) and the failure is rethrown, so the route answers
    // grant_write_failed. The approval stays consumed. If the retire fails too, the base row has no detail row and a detail-driven lease refuses.
    private async Task SaveDetailOrRetireAsync(GrantRequest request, GrantDetail detail, Guid grantId, Guid approvalId, CancellationToken ct)
    {
        try
        {
            await _detailWriters[detail.Kind].SaveAsync(grantId, detail.Body, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var retired = false;
            try
            {
                retired = await _writer.RevokeGrantAsync(request.AgentId, request.Service, approvalId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception r) when (r is not OperationCanceledException)
            {
                // Reported through the audit entry below as not retired; the original failure is what the caller sees.
            }

            await TryAuditAsync(request, detail.Kind, retired).ConfigureAwait(false);
            throw;
        }
    }

    private async Task TryAuditAsync(GrantRequest request, string detailKind, bool retired)
    {
        try
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("agent", request.AgentId);
                w.WriteString("service", request.Service);
                w.WriteString("detail_kind", detailKind);
                w.WriteBoolean("base_grant_retired", retired);
                w.WriteEndObject();
            }

            await _audit.AppendAsync(
                new AuditEntry(_time.GetUtcNow(), AuditActor, DetailFailedKind, System.Text.Encoding.UTF8.GetString(stream.ToArray())), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The audit is best effort here; the write failure is already being rethrown.
        }
    }

    /// <summary>Null when the request has no detail or the detail is acceptable. Otherwise the reason, with <paramref name="unsupported"/> true when no module serves its kind.</summary>
    private string? CheckDetail(GrantRequest request, out bool unsupported)
    {
        unsupported = false;
        if (request.Detail is not { } detail)
        {
            return null;
        }

        if (!_detailWriters.TryGetValue(detail.Kind, out var writer))
        {
            unsupported = true;
            return "No installed module serves grant detail of this kind.";
        }

        return writer.Check(request.Kind, detail.Body);
    }

    /// <summary>
    /// Retires the agent's active grant for the service and audits who did it. Needs no approval (it only narrows). The writer wants an
    /// id on every change, so a fresh revocation id (never an approval id) is recorded in its audit entry and row.
    /// </summary>
    /// <returns>True when a grant was active and is now retired.</returns>
    public async Task<bool> RevokeAsync(string agentId, string service, Guid ownerPrincipalId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        var revocationId = Guid.CreateVersion7(_time.GetUtcNow());
        var revoked = await _writer.RevokeGrantAsync(agentId, service, revocationId, ct).ConfigureAwait(false);
        await _audit.AppendAsync(
            new AuditEntry(_time.GetUtcNow(), AuditActor, RevokedByOwnerKind, RevokePayload(agentId, service, revocationId, revoked), $"owner:{ownerPrincipalId:D}"),
            ct).ConfigureAwait(false);
        return revoked;
    }

    private async Task<bool> SignatureHoldsAsync(ApprovalRequest row, CancellationToken ct)
    {
        if (row.DeviceId is null || row.Signature is null || row.DecidedBy is null || !ApprovalSignature.IsValidDeviceId(row.DeviceId))
        {
            return false;
        }

        var key = await _keys.FindAsync(row.DeviceId, ct).ConfigureAwait(false);
        if (key is null || key.Revoked || key.OwnerId != row.DecidedBy)
        {
            return false;
        }

        var message = ApprovalSignature.Message(row.Id, ApprovalDecision.Approve, row.ArgsHash, row.ExpiresAt, row.DeviceId);
        return ApprovalSignature.Verify(key.PublicKeySpki, message, row.Signature);
    }

    private static DispatchContext Context(GrantRequest request, DateTimeOffset now) => new(
        request.AgentId,
        Guid.Empty,
        SessionRoles.Reader,
        GrantRequest.ToolName,
        Platform: null,
        Target: null,
        request.ArgsJson(),
        SessionTaint.Clean,
        now);

    private static string RevokePayload(string agentId, string service, Guid revocationId, bool revoked)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("agent", agentId);
            w.WriteString("service", service);
            w.WriteString("revocation", revocationId.ToString("D"));
            w.WriteBoolean("revoked", revoked);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
