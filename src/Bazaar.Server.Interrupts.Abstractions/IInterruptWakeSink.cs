namespace Bazaar.Server.Interrupts;

/// <summary>
/// Told after a frame is pushed, so the runtime can wake the agent (doc 06 "Wake model": interrupt is the highest-priority
/// wake reason; doc 24). The push has already committed; a failure here never undoes it.
/// </summary>
public interface IInterruptWakeSink
{
    Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default);
}
