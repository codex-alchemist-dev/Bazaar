using Bazaar.Contracts.Soul;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>
/// Runs the retirement steps for one Soul and agent in a fixed order (docs/design/07-soul-system.md, work package 6):
/// <list type="number">
/// <item>end the agent's Soul binding first, so it resolves to no Soul and cannot post (doc 06 "Retired"; skipped when no
/// <see cref="ISoulBindingAdmin"/> is given, and idempotent, so a repeat run does not record it twice);</item>
/// <item>revoke Passport entries;</item>
/// <item>revoke tokens;</item>
/// <item>stop the agent's VM child disks (both VMs);</item>
/// <item>delete each child disk once its retention has passed, or when the owner confirmed (default retention: until the owner confirms);</item>
/// <item>delete the parent disks, only after the children are gone, when each parent's image is retired and has no other live children.</item>
/// </list>
/// A step the ledger records as done is reported as already done and its port is not called again. A failing step is
/// recorded and the run goes on, so one broken revocation never blocks the rest. Soul data is never read or written here:
/// the Soul's version chain is kept (docs/design/16, "Retire").
/// </summary>
// Registered by SoulsComponent; SoulRetirementObserver invokes it from the agent lifecycle observer seam.
public sealed class RetirementCoordinator(
    IPassportRevoker passports,
    ITokenRevoker tokens,
    IVmDiskRetirer disks,
    IRetirementLedger ledger,
    TimeProvider clock,
    ISoulBindingAdmin? bindings = null)
{
    /// <summary>Runs every applicable step once, or reports what a previous run already did. Never throws for a step failure.</summary>
    public async Task<RetirementReport> RetireAsync(RetirementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var subject = request.Subject;
        if (bindings is not null)
            await bindings.RetireAsync(subject.AgentId, "Soul retirement", cancellationToken).ConfigureAwait(false);

        var completed = (await ledger.ReadAsync(subject, cancellationToken).ConfigureAwait(false))
            .Where(r => r.Status is RetirementStepStatus.Done or RetirementStepStatus.AlreadyDone)
            .Select(r => r.Step)
            .ToHashSet();

        var steps = new List<RetirementStepResult>
        {
            await RunAsync(subject, RetirementStepKind.PassportRevocation, completed, null,
                () => passports.RevokeAsync(subject, cancellationToken), cancellationToken).ConfigureAwait(false),
            await RunAsync(subject, RetirementStepKind.TokenRevocation, completed, null,
                () => tokens.RevokeAsync(subject, cancellationToken), cancellationToken).ConfigureAwait(false),
        };

        var children = request.ChildDisks ?? [];
        var childrenGone = children.Count == 0;
        if (children.Count > 0)
        {
            steps.Add(await RunAsync(subject, RetirementStepKind.VmStop, completed, null,
                () => ForEachAsync(children, child => disks.StopAsync(child, cancellationToken)), cancellationToken).ConfigureAwait(false));

            var deleted = await DeleteChildDisksAsync(subject, children, request.OwnerConfirmedVmDeletion, completed, cancellationToken).ConfigureAwait(false);
            steps.Add(deleted);
            childrenGone = deleted.Status is RetirementStepStatus.Done or RetirementStepStatus.AlreadyDone;
        }

        var parents = request.ParentDisks ?? [];
        if (parents.Count > 0)
        {
            // A parent is never touched before every child cut from it is gone.
            var parentGate = childrenGone ? ParentGate(parents) : new RetirementStepResult(
                RetirementStepKind.VmParentDiskDelete,
                RetirementStepStatus.Deferred,
                "Waits until the child disks are deleted.");
            steps.Add(await RunAsync(subject, RetirementStepKind.VmParentDiskDelete, completed, parentGate,
                () => ForEachAsync(parents, parent => disks.DeleteParentDiskAsync(parent, cancellationToken)), cancellationToken).ConfigureAwait(false));
        }

        return new RetirementReport(subject.SoulId, subject.AgentId, steps);
    }

    /// <summary>
    /// Deletes each child disk whose hold has passed, or all of them when the owner confirmed. Disks still held stay, and the step is
    /// then Deferred (not recorded as done), so a later run deletes them. The step counts as done only when every disk is gone.
    /// </summary>
    private async Task<RetirementStepResult> DeleteChildDisksAsync(
        SoulRetirementSubject subject,
        IReadOnlyList<VmChildDisk> children,
        bool ownerConfirmed,
        HashSet<RetirementStepKind> completed,
        CancellationToken cancellationToken)
    {
        const RetirementStepKind kind = RetirementStepKind.VmChildDiskDelete;
        if (completed.Contains(kind))
            return new RetirementStepResult(kind, RetirementStepStatus.AlreadyDone, "Completed in an earlier run.");

        var now = clock.GetUtcNow();
        var due = ownerConfirmed ? children : children.Where(c => now >= c.RetainUntil).ToList();
        var held = children.Where(c => !due.Contains(c)).ToList();

        var result = due.Count == 0
            ? HeldResult(held)
            : await ExecuteAsync(kind, () => ForEachAsync(due, child => disks.DeleteChildDiskAsync(child, cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (result.Status is RetirementStepStatus.Done or RetirementStepStatus.AlreadyDone && held.Count > 0)
            result = HeldResult(held);

        await ledger.RecordAsync(subject, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>The Deferred result for child disks that are still held, with the earliest release time or the owner hold.</summary>
    private static RetirementStepResult HeldResult(List<VmChildDisk> held)
    {
        var until = held.Min(c => c.RetainUntil);
        var reason = until == DateTimeOffset.MaxValue
            ? $"{held.Count} child disk(s) are kept until the owner confirms deletion."
            : $"{held.Count} child disk(s) are retained until {until:O}.";
        return new RetirementStepResult(RetirementStepKind.VmChildDiskDelete, RetirementStepStatus.Deferred, reason);
    }

    /// <summary>A parent disk is never deleted while another child uses it, or before its image is retired.</summary>
    private static RetirementStepResult? ParentGate(IReadOnlyList<VmParentDisk> parents)
    {
        var reasons = new List<string>();
        foreach (var parent in parents)
        {
            if (parent.OtherLiveChildren > 0)
                reasons.Add($"Parent image {parent.ImageId} still has {parent.OtherLiveChildren} live child disk(s).");
            else if (!parent.ImageRetired)
                reasons.Add($"Parent image {parent.ImageId} is not retired.");
        }

        // One refused parent holds the whole step, so the run reports it and a later run reconsiders every parent.
        return reasons.Count == 0
            ? null
            : new RetirementStepResult(RetirementStepKind.VmParentDiskDelete, RetirementStepStatus.Refused, string.Join(" ", reasons));
    }

    /// <summary>
    /// Runs a port over every disk. A failing disk does not stop the others; the failures are thrown together at the end, so the step
    /// is recorded as failed and a re-run calls each (idempotent) port again. Done when any disk changed, AlreadyDone when none did.
    /// </summary>
    private static async Task<RetirementStepStatus> ForEachAsync<T>(IReadOnlyList<T> items, Func<T, Task<RetirementStepStatus>> action)
    {
        var failures = new List<string>();
        var changed = false;
        foreach (var item in items)
        {
            try
            {
                changed |= await action(item).ConfigureAwait(false) == RetirementStepStatus.Done;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(ex.Message);
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(" ", failures));
        return changed ? RetirementStepStatus.Done : RetirementStepStatus.AlreadyDone;
    }

    /// <summary>
    /// Runs one step. A step already completed in an earlier run is reported as already done without calling its port.
    /// A non-null <paramref name="gate"/> stops the step before its port runs. The outcome is recorded either way.
    /// </summary>
    private async Task<RetirementStepResult> RunAsync(
        SoulRetirementSubject subject,
        RetirementStepKind kind,
        HashSet<RetirementStepKind> completed,
        RetirementStepResult? gate,
        Func<Task<RetirementStepStatus>> action,
        CancellationToken cancellationToken)
    {
        if (completed.Contains(kind))
            return new RetirementStepResult(kind, RetirementStepStatus.AlreadyDone, "Completed in an earlier run.");

        var result = gate ?? await ExecuteAsync(kind, action, cancellationToken).ConfigureAwait(false);
        await ledger.RecordAsync(subject, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Calls a port. A thrown error becomes a failed result. Cancellation still propagates.</summary>
    private static async Task<RetirementStepResult> ExecuteAsync(
        RetirementStepKind kind,
        Func<Task<RetirementStepStatus>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            var status = await action().ConfigureAwait(false);
            return status is RetirementStepStatus.Done or RetirementStepStatus.AlreadyDone
                ? new RetirementStepResult(kind, status, null)
                : new RetirementStepResult(kind, RetirementStepStatus.Failed, $"Port reported {status}, not a success.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new RetirementStepResult(kind, RetirementStepStatus.Failed, ex.Message);
        }
    }
}
