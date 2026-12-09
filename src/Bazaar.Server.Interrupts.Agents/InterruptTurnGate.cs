using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Interrupts.Agents;

/// <summary>
/// Joins the turn loop to the interrupt stack (doc 24 section 3, doc 06 "Concurrency and recovery"). At a tool boundary the runner polls it:
/// an active frame no turn has claimed suspends the running turn, which stays running with its steps and inbox claims. When the turn that
/// served the frame ends with a final message, the gate pops the frame and re-enters the suspended turn through <see cref="ITurnResumer"/>.
/// The resumer is a factory because the runner itself is the resumer and holds this gate: resolving it at construction would be a cycle. The link between frame and turn is the <c>interrupt_frame</c> row, so a crash between suspend and resume, or between pop and resume, is
/// found again by <see cref="ResumeDueAsync"/>.
/// </summary>
public sealed partial class InterruptTurnGate(
    IInterruptStackService stack,
    IInterruptResumeStore store,
    Func<ITurnResumer> resumer,
    ITurnStore turns,
    ILogger<InterruptTurnGate>? logger = null) : ITurnInterruptGate, IDisposable
{
    /// <summary>The inbox source reference prefix the interrupt wake sink writes (<c>interrupt:&lt;frame id&gt;</c>).</summary>
    public const string SourceRefPrefix = "interrupt:";

    private readonly SemaphoreSlim _resuming = new(1, 1);
    private readonly ILogger _log = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<InterruptTurnGate>.Instance;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Resuming turn {TurnId} (agent {AgentId}) after interrupt frame {FrameId} failed; the sweep retries.")]
    private static partial void LogResumeFailed(ILogger logger, Guid turnId, Guid agentId, Guid frameId, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Interrupt frame {FrameId} (agent {AgentId}) could not be popped after its turn ended: {Reason}")]
    private static partial void LogPopFailed(ILogger logger, Guid frameId, Guid agentId, string reason);

    /// <inheritdoc />
    public void Dispose() => _resuming.Dispose();

    /// <inheritdoc />
    public async ValueTask<TurnInterruptSignal?> PollAsync(TurnRunRequest request, Guid turnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var frame = await store.FindUnclaimedActiveAsync(request.AgentId, cancellationToken).ConfigureAwait(false);
        // A turn never suspends for the frame it is serving.
        return frame is null || ServedFrames(request).Contains(frame.Id) ? null : new TurnInterruptSignal(frame.Id);
    }

    /// <inheritdoc />
    public async ValueTask<bool> SuspendAsync(TurnRunRequest request, Guid turnId, TurnInterruptSignal signal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(signal);
        return await store.RecordSuspendedAsync(
            signal.FrameId, request.AgentId, turnId, InterruptTurnRequestJson.Write(request), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask EndedAsync(TurnRunRequest request, TurnRunOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(outcome);
        // Only a finished interrupt turn ends its frame. A failed or capped one leaves the frame active, its wake item is released, and the
        // next wake serves it again; the owner can also pop it.
        if (outcome.Reason != TurnEndReason.FinalMessage)
            return;
        var served = ServedFrames(request);
        if (served.Count == 0)
            return;

        foreach (var frameId in served)
        {
            try
            {
                await stack.PopAsync(request.AgentId, frameId, cancellationToken).ConfigureAwait(false);
            }
            catch (InterruptStackException ex)
            {
                // Not the top (a newer frame sits above it) or not this agent's: nothing to resume from this turn.
                LogPopFailed(_log, frameId, request.AgentId, ex.Message);
            }
        }

        await ResumeDueAsync(request.AgentId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Re-enters every turn whose frame is done or cancelled and that has not been resumed. Called after a pop and by the sweep, so a
    /// resume lost to a crash or a busy lease is retried. Returns how many turns were re-entered.
    /// </summary>
    public async Task<int> ResumeDueAsync(Guid? agentId, CancellationToken cancellationToken)
    {
        await _resuming.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var resumed = 0;
            foreach (var due in await store.ListDueAsync(agentId, cancellationToken).ConfigureAwait(false))
            {
                if (await ResumeOneAsync(due, cancellationToken).ConfigureAwait(false))
                    resumed++;
            }

            return resumed;
        }
        finally
        {
            _resuming.Release();
        }
    }

    private async Task<bool> ResumeOneAsync(SuspendedTurn due, CancellationToken ct)
    {
        try
        {
            // A turn that is no longer running has nothing to resume (someone ended it). Settle the row so the sweep stops asking.
            if (await turns.GetAsync(due.TurnId, ct).ConfigureAwait(false) is not { Status: Bazaar.Server.Agents.TurnStatus.Running })
            {
                await store.MarkResumedAsync(due.FrameId, ct).ConfigureAwait(false);
                return false;
            }

            var outcome = await resumer().ResumeAsync(due.TurnId, InterruptTurnRequestJson.Read(due.RequestJson), ct).ConfigureAwait(false);
            // A busy lease means the agent is running something else right now: leave the row for the next sweep.
            if (outcome.Reason == TurnEndReason.LeaseLost)
                return false;
            await store.MarkResumedAsync(due.FrameId, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogResumeFailed(_log, due.TurnId, due.AgentId, due.FrameId, ex);
            return false;
        }
    }

    private static HashSet<Guid> ServedFrames(TurnRunRequest request)
    {
        var served = new HashSet<Guid>();
        foreach (var item in request.InboxRefs ?? [])
        {
            if (item.SourceRef is { } source
                && source.StartsWith(SourceRefPrefix, StringComparison.Ordinal)
                && Guid.TryParse(source.AsSpan(SourceRefPrefix.Length), out var id))
                served.Add(id);
        }

        return served;
    }
}
