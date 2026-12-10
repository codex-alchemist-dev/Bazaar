namespace Bazaar.Server.Gc.Mentions;

/// <summary>
/// Told when a person (the owner or a human member) has posted a message to a GC through the wire. The agent runtime uses it to reset a thread's
/// loop-guard counters: agent messages are counted "since a human message" (doc 06, "Loop guards and scheduling"), so without this signal the
/// count never goes down. An observer runs after the message is committed, must be quick, and must not throw: a failure is swallowed and
/// never fails the send.
/// </summary>
public interface IGcHumanMessageObserver
{
    /// <summary>A person posted a message to <paramref name="gcId"/>.</summary>
    void OnHumanMessage(Guid gcId);
}
