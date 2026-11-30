namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// RyuseiFuda's side of <see cref="IRyuseiExternalEventSink"/>: validates the event, maps it to an envelope and hands it to the
/// event bridge, which matches triggers inside the event's project only (doc 38, WP-R6).
/// </summary>
public sealed class RyuseiExternalEventSink(RyuseiEventBridge bridge, TimeProvider time) : IRyuseiExternalEventSink
{
    private const string _emptyPayload = "{}";

    /// <inheritdoc />
    public async Task<int> PublishAsync(RyuseiExternalEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!RyuseiExternalEventKinds.IsKnown(evt.Kind))
        {
            throw new ArgumentException($"'{evt.Kind}' is not an external event kind.", nameof(evt));
        }

        if (evt.ProjectId == Guid.Empty)
        {
            throw new ArgumentException("An external event belongs to a project.", nameof(evt));
        }

        var isVault = evt.Kind == RyuseiExternalEventKinds.VaultChanged;
        if (isVault && string.IsNullOrWhiteSpace(evt.VaultPath))
        {
            throw new ArgumentException("A vault.changed event carries the document path.", nameof(evt));
        }

        var envelope = new RyuseiEventEnvelope(
            evt.Kind,
            evt.ProjectId,
            TaskId: null,
            GcId: null,
            AuthorAgentId: null,
            VaultPath: isVault ? evt.VaultPath : null,
            PayloadJson: evt.PayloadJson ?? _emptyPayload);
        var result = await bridge.HandleAsync(envelope, time.GetUtcNow(), ct).ConfigureAwait(false);
        return result.Fired;
    }
}
