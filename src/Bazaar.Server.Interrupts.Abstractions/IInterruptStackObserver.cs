namespace Bazaar.Server.Interrupts;

/// <summary>
/// Told after the stack store has committed a change (doc 24 section 3). The announcer that writes the GC lines is one observer. An
/// observer that throws never fails or undoes the push or pop: the stack row is the truth and the announcement is best effort.
/// </summary>
public interface IInterruptStackObserver
{
    /// <summary>A new frame was pushed and is now the active top. An identical system push that collapsed into a live frame is not reported.</summary>
    Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default);

    /// <summary>A push was refused because two frames were already live (depth 2). Nothing changed.</summary>
    Task OnPushRefusedAsync(Guid agentId, InterruptSource source, Guid gcId, CancellationToken cancellationToken = default);

    /// <summary>The active top frame was popped. <paramref name="resumed"/> is the frame beneath it, now active again, or null.</summary>
    Task OnPoppedAsync(InterruptFrame popped, InterruptFrame? resumed, CancellationToken cancellationToken = default);
}
