using System.Security.Cryptography;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Client.Tui.Approvals;

/// <summary>
/// The approval step-up for the server TUI (doc 58 section 4a, PROPOSED). Waits for an approval-key device to record its signed approval of the
/// pending row, and hands the stored signature on, base64, as the opaque proof. The proof goes only to <see cref="DeviceApprovalDecider"/>.
/// </summary>
public sealed class DeviceStepUp : IOpsStepUp
{
    private readonly DeviceApprovalWaiter _waiter;

    /// <summary>Creates the step-up over the approval store.</summary>
    public DeviceStepUp(IApprovalStore store, TimeProvider clock, TuiStepUpOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        _waiter = new DeviceApprovalWaiter(store, clock, options);
    }

    /// <inheritdoc />
    public async Task<OpsStepUpResult> RequestAsync(OpsStepUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action != "approval.approve")
        {
            return new OpsStepUpResult(false, Reason: "Unknown step-up action.");
        }

        var answer = await _waiter.WaitAsync(request.Subject, ct).ConfigureAwait(false);
        if (answer.Decided is not { } row)
        {
            return new OpsStepUpResult(false, Reason: answer.Reason);
        }

        return row.Status is ApprovalStatus.Approved or ApprovalStatus.Consumed && row.Signature is { Length: > 0 } signature
            ? new OpsStepUpResult(true, Convert.ToBase64String(signature))
            : new OpsStepUpResult(false, Reason: "The request was refused on the device.");
    }
}

/// <summary>
/// Reports a device's signed decision to the TUI (doc 58 section 4a, PROPOSED). Writes nothing: the approval service already recorded the
/// decision when the device posted it, and every decided row carries the device's signature (migration common/0011).
/// </summary>
public sealed class DeviceApprovalDecider : IOpsApprovalDecider
{
    private readonly IApprovalStore _store;
    private readonly DeviceApprovalWaiter _waiter;

    /// <summary>Creates the decider over the approval store.</summary>
    public DeviceApprovalDecider(IApprovalStore store, TimeProvider clock, TuiStepUpOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _waiter = new DeviceApprovalWaiter(store, clock, options);
    }

    /// <inheritdoc />
    public async Task<OpsWriteResult> DecideAsync(Guid actorPrincipalId, string approvalId, bool approve, string? stepUpProof, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(approvalId);
        if (approve)
        {
            return await ConfirmApprovedAsync(approvalId, stepUpProof, ct).ConfigureAwait(false);
        }

        // A refusal also comes from a device: a denied row must carry the device's signature, so the terminal waits for it.
        var answer = await _waiter.WaitAsync(approvalId, ct).ConfigureAwait(false);
        if (answer.Decided is not { } row)
        {
            return new OpsWriteResult(false, answer.Reason);
        }

        return row.Status == ApprovalStatus.Denied
            ? new OpsWriteResult(true)
            : new OpsWriteResult(false, "The request was approved on a device, not refused.");
    }

    private async Task<OpsWriteResult> ConfirmApprovedAsync(string approvalId, string? proof, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(proof) || !Guid.TryParse(approvalId, out var id))
        {
            return new OpsWriteResult(false, "Approving needs a signed approval from a device.");
        }

        byte[] given;
        try
        {
            given = Convert.FromBase64String(proof);
        }
        catch (FormatException)
        {
            return new OpsWriteResult(false, "The signed approval was not valid.");
        }

        var row = await _store.GetAsync(id, ct).ConfigureAwait(false);
        return row is { Status: ApprovalStatus.Approved or ApprovalStatus.Consumed, Signature: { } stored } && CryptographicOperations.FixedTimeEquals(stored, given)
            ? new OpsWriteResult(true)
            : new OpsWriteResult(false, "No device approved this request.");
    }
}
