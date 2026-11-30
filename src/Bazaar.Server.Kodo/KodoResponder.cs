using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Server.Kodo;

/// <summary>What an action runner was asked to do: one control the owner approved, with the key that makes a resend safe.</summary>
public sealed record KodoActionRequest(string Control, string IdempotencyKey, KodoCaller Caller);

/// <summary>What an action runner did. <see cref="Started"/> means the action was handed over, not that it finished: Kodo's verify step reports the end.</summary>
public sealed record KodoActionResult(bool Started, string Code, string Message)
{
    /// <summary>True when the action is waiting on its own approval; nothing ran yet and the client should ask again after approving.</summary>
    public bool Pending { get; init; }

    /// <summary>The action asked for an approval of its own and is waiting for it.</summary>
    public static KodoActionResult AwaitingApproval(string message) => new(false, "approval_pending", message) { Pending = true };

    /// <summary>The action was handed to whatever carries it out.</summary>
    public static KodoActionResult Handed(string message) => new(true, "started", message);

    /// <summary>The action could not start, with a stable code.</summary>
    public static KodoActionResult Failed(string code, string message) => new(false, code, message);
}

/// <summary>
/// Carries out one control (doc 46 sections 14.5 and 16). A runner never decides whether it may run: the Responder calls it only after
/// the owner's signed approval, so a runner holds no approval logic and cannot be asked to skip it.
/// </summary>
public interface IKodoActionRunner
{
    /// <summary>The control this runner carries out (<c>restart</c>, <c>isolate</c>, <c>rollback</c>).</summary>
    string Control { get; }

    /// <summary>
    /// True when the runner asks for its own approval (for example through the Kodo approval gate), so the Responder must not ask a
    /// second time. Defaults to false: the Responder gates the control.
    /// </summary>
    bool OwnsApproval => false;

    /// <summary>Starts the action. Throws only for a bug; an expected failure is a <see cref="KodoActionResult"/>.</summary>
    ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The Responder's approval gate for controls (doc 46 sections 2, 14.5 and 16, doc 15). Every control is a high-impact action, so the first
/// request only asks the owner: it files a Tier 2 approval through <see cref="IOwnerApprovalEnqueuer"/> and answers
/// <c>approval_pending</c>. The owner's decision carries a signature from an enrolled device key, which is the step-up. The client sends
/// the same request again with the same <c>Idempotency-Key</c>; once the approval is signed and approved it is consumed exactly once and
/// the runner starts. A repeat after that answers <c>already_run</c> and runs nothing. Denied, expired and unsigned approvals refuse.
/// </summary>
public sealed class KodoResponder(
    IOwnerApprovalEnqueuer enqueuer,
    IApprovalStore approvals,
    IEnumerable<IKodoActionRunner> runners,
    TimeProvider time,
    IReadOnlySet<Cdax.Kodo.Responder.UnattendedRecovery>? unattended = null) : IKodoControlHandler
{
    /// <summary>The agent id the approval is filed under.</summary>
    public const string ApprovalAgent = "kodo";

    /// <summary>Prefix of the approval tool name; the control is appended (<c>kodo.control.restart</c>).</summary>
    public const string ToolPrefix = "kodo.control.";

    private readonly Dictionary<string, IKodoActionRunner> _runners = runners.ToDictionary(r => r.Control, StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<KodoControlOutcome> HandleAsync(KodoControlRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_runners.TryGetValue(request.Control, out IKodoActionRunner? runner))
        {
            return KodoControlOutcome.Refuse("no_runner", "No action runner is installed for this control.");
        }

        // Owner decision 2026-11-19: approval stays the default; the setting may allow only the unattended host restart. Rollback and isolate
        // are not in the setting's vocabulary, so nothing can waive their step-up. The route still audits the request.
        if (request.Control == "restart" && unattended?.Contains(Cdax.Kodo.Responder.UnattendedRecovery.HostRestart) == true)
        {
            return ToOutcome(await RunAsync(runner, request, "started_unattended", cancellationToken).ConfigureAwait(false));
        }

        if (runner.OwnsApproval)
        {
            return ToOutcome(await RunAsync(runner, request, null, cancellationToken).ConfigureAwait(false));
        }

        string tool = ToolPrefix + request.Control;
        Guid id;
        try
        {
            id = await enqueuer.EnqueueAsync(
                new OwnerApprovalEnqueueRequest(ApprovalAgent, tool, ActionKey(request), Summary(request)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OwnerApprovalRateLimitedException)
        {
            return KodoControlOutcome.Refuse("approval_rate_limited", "Too many approval requests this hour. Try again later.");
        }

        ApprovalRequest? row = await approvals.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (row is null || !string.Equals(row.Tool, tool, StringComparison.Ordinal))
        {
            return KodoControlOutcome.Refuse("approval_mismatch", "The stored approval does not match this control.");
        }

        if (row.Status == ApprovalStatus.Pending && row.ExpiresAt <= time.GetUtcNow())
        {
            return KodoControlOutcome.Refuse("approval_expired", "The approval request expired. Send the control again with a new key.");
        }

        switch (row.Status)
        {
            case ApprovalStatus.Pending:
                return new KodoControlOutcome(true, "approval_pending", "Waiting for the owner to approve. Send the same request again after approving.");
            case ApprovalStatus.Denied:
                return KodoControlOutcome.Refuse("approval_denied", "The owner refused this control.");
            case ApprovalStatus.Expired:
                return KodoControlOutcome.Refuse("approval_expired", "The approval request expired. Send the control again with a new key.");
            case ApprovalStatus.Consumed:
                return new KodoControlOutcome(true, "already_run", "This control already ran for this request.");
        }

        // Approved: only a decision signed by an enrolled device key counts as the step-up.
        if (row.Signature is not { Length: > 0 } || string.IsNullOrEmpty(row.DecidedBy) || string.IsNullOrEmpty(row.DeviceId) || row.ExpiresAt <= time.GetUtcNow())
        {
            return KodoControlOutcome.Refuse("approval_unsigned", "The approval has no valid owner signature, so nothing ran.");
        }

        // Consumed before the runner starts, by compare-and-set: two racing resends cannot both run it, and a runner that fails never
        // reuses the grant (the client asks again with a new key).
        ApprovalRequest consumed = row with { Status = ApprovalStatus.Consumed, ConsumedAt = time.GetUtcNow() };
        if (!await approvals.TryReplaceAsync(id, ApprovalStatus.Approved, consumed, cancellationToken).ConfigureAwait(false))
        {
            return new KodoControlOutcome(true, "already_run", "This control already ran for this request.");
        }

        return ToOutcome(await RunAsync(runner, request, null, cancellationToken).ConfigureAwait(false));
    }

    private static async ValueTask<KodoActionResult> RunAsync(IKodoActionRunner runner, KodoControlRequest request, string? codeOverride, CancellationToken cancellationToken)
    {
        try
        {
            KodoActionResult result = await runner.RunAsync(new KodoActionRequest(request.Control, request.IdempotencyKey, request.Caller), cancellationToken).ConfigureAwait(false);
            return codeOverride is not null && result.Started ? result with { Code = codeOverride } : result;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            return KodoActionResult.Failed("runner_failed", "The action could not be started.");
        }
    }

    private static KodoControlOutcome ToOutcome(KodoActionResult result) =>
        result.Pending
            ? new KodoControlOutcome(true, result.Code, result.Message)
            : result.Started
                ? new KodoControlOutcome(true, result.Code, result.Message)
                : KodoControlOutcome.Refuse(result.Code, result.Message);

    /// <summary>One stable key per (control, idempotency key): at most 128 characters whatever the client sent.</summary>
    internal static string ActionKey(KodoControlRequest request) =>
        "kodo.control." + request.Control + "." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.IdempotencyKey)))[..32];

    private static string Summary(KodoControlRequest request) =>
        $"Kodo control: {request.Control}. Asked by a {request.Caller.Kind} principal. It runs once, only after you approve.";
}
