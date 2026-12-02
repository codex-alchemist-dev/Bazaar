using Bazaar.Server.Kodo.Incidents;
using Cdax.Kodo.Incidents;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo.Incidents;

/// <summary>
/// The incident freeze (doc 46 section 16.3 item 2) as a fan-out over every registered <see cref="IKodoFreezeListener"/>. A listener that
/// throws never stops the others: every listener is called, and the failures are logged by name and reported after the last one as an
/// <see cref="IOException"/> (the seam's contract), so the incident controller still sees that the freeze was not fully applied.
/// </summary>
internal sealed partial class FanOutFreezeSink(IEnumerable<IKodoFreezeListener> listeners, ILogger<FanOutFreezeSink> logger) : IIncidentFreezeSink
{
    private readonly IKodoFreezeListener[] _listeners = [.. listeners];

    public ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken) =>
        RunAsync(incidentId, apply: true, cancellationToken);

    public ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken) =>
        RunAsync(incidentId, apply: false, cancellationToken);

    private async ValueTask RunAsync(string incidentId, bool apply, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        List<Exception>? failures = null;
        foreach (IKodoFreezeListener listener in _listeners)
        {
            try
            {
                if (apply)
                {
                    await listener.ApplyAsync(incidentId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await listener.ReleaseAsync(incidentId, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                LogListenerFailed(logger, listener.Name, apply ? "apply" : "release", error);
                (failures ??= []).Add(error);
            }
        }

        if (failures is not null)
        {
            throw new IOException("One or more freeze listeners failed.", new AggregateException(failures));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Freeze listener {Listener} failed to {Action}.")]
    private static partial void LogListenerFailed(ILogger logger, string listener, string action, Exception error);
}
