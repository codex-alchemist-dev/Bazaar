namespace Bazaar.Server.Gc.Read;

/// <summary>How the listener holds its connection.</summary>
/// <param name="ReconnectMin">First wait after the connection drops.</param>
/// <param name="ReconnectMax">Longest wait between reconnect attempts.</param>
/// <param name="Heartbeat">Idle time after which the listener checks its connection, so a half-open socket is noticed.</param>
public sealed record GcListenerOptions(TimeSpan ReconnectMin, TimeSpan ReconnectMax, TimeSpan Heartbeat)
{
    public static GcListenerOptions Default { get; } = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
}
