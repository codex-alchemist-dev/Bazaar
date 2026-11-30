using System.Net;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The IMAP listener's settings after they were clamped to the floors of <see cref="BuiltInMailFloors"/>. Build it with
/// <see cref="Create"/>: it never returns a record that loosens a floor, whatever the caller passed. The fixed limits (line, literal,
/// failed commands, failed logins per connection) are not parameters at all.
/// </summary>
public sealed record ImapListenerOptions
{
    private ImapListenerOptions()
    {
    }

    /// <summary>The address to bind. Loopback unless the wide bind was approved.</summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>The TCP port (implicit TLS). 0 asks the OS for a free one (tests).</summary>
    public int Port { get; init; }

    /// <summary>Longest command line in bytes, always <see cref="BuiltInMailFloors.ImapMaxLineBytes"/>.</summary>
    public int MaxLineBytes { get; init; }

    /// <summary>Largest literal in bytes, always <see cref="BuiltInMailFloors.ImapMaxLiteralBytes"/>.</summary>
    public int MaxLiteralBytes { get; init; }

    /// <summary>Failed commands per connection.</summary>
    public int MaxFailedCommands { get; init; }

    /// <summary>Failed logins per connection, always <see cref="BuiltInMailFloors.MaxFailedAuthPerConnection"/>.</summary>
    public int MaxFailedAuthPerConnection { get; init; }

    /// <summary>Failed logins per client address per hour.</summary>
    public int AuthFailuresPerIpPerHour { get; init; }

    /// <summary>Open connections per client address.</summary>
    public int ConnectionsPerIp { get; init; }

    /// <summary>Open connections across all listeners.</summary>
    public int GlobalConnections { get; init; }

    /// <summary>Longest session.</summary>
    public TimeSpan MaxSession { get; init; }

    /// <summary>Longest wait for the next command from a quiet client.</summary>
    public TimeSpan IdleCap { get; init; }

    /// <summary>Longest one IDLE.</summary>
    public TimeSpan IdleMax { get; init; }

    /// <summary>Longest a write may block.</summary>
    public TimeSpan WriteTimeout { get; init; }

    /// <summary>Longest the rest of a line or literal may take after its first byte.</summary>
    public TimeSpan PartialCommandWait { get; init; }

    /// <summary>How often an IDLE session looks for new mail.</summary>
    public TimeSpan IdlePoll { get; init; }

    /// <summary>Messages one FETCH, STORE or SEARCH may touch without bodies.</summary>
    public int MaxFetchMessages { get; init; }

    /// <summary>Messages one FETCH may touch when it reads bodies.</summary>
    public int MaxFetchBodies { get; init; }

    /// <summary>Messages one FETCH may touch when it asks for ENVELOPE or BODYSTRUCTURE but no message text.</summary>
    public int MaxFetchStructures { get; init; }

    /// <summary>
    /// Builds options clamped to the floors. Each count or duration that is zero, negative or above its floor is replaced by the
    /// floor, so a bad setting makes the server stricter or equal to the default and never looser.
    /// </summary>
    public static ImapListenerOptions Create(
        IPAddress address,
        int port,
        int authFailuresPerIpPerHour = BuiltInMailFloors.MaxAuthFailuresPerIpHour,
        int connectionsPerIp = BuiltInMailFloors.MaxConnectionsPerIp,
        int globalConnections = BuiltInMailFloors.MaxConnectionsGlobal,
        TimeSpan? maxSession = null,
        TimeSpan? idleCap = null,
        TimeSpan? idleMax = null,
        TimeSpan? writeTimeout = null,
        TimeSpan? partialCommandWait = null,
        TimeSpan? idlePoll = null,
        int maxFetchMessages = BuiltInMailFloors.ImapMaxFetchMessages,
        int maxFailedCommands = BuiltInMailFloors.ImapMaxFailedCommands)
    {
        ArgumentNullException.ThrowIfNull(address);
        var fetch = Clamp(maxFetchMessages, BuiltInMailFloors.ImapMaxFetchMessages);
        return new ImapListenerOptions
        {
            Address = address,
            Port = port is >= 0 and <= 65535 ? port : throw new ArgumentOutOfRangeException(nameof(port)),
            MaxLineBytes = BuiltInMailFloors.ImapMaxLineBytes,
            MaxLiteralBytes = BuiltInMailFloors.ImapMaxLiteralBytes,
            MaxFailedCommands = Clamp(maxFailedCommands, BuiltInMailFloors.ImapMaxFailedCommands),
            MaxFailedAuthPerConnection = BuiltInMailFloors.MaxFailedAuthPerConnection,
            AuthFailuresPerIpPerHour = Clamp(authFailuresPerIpPerHour, BuiltInMailFloors.MaxAuthFailuresPerIpHour),
            ConnectionsPerIp = Clamp(connectionsPerIp, BuiltInMailFloors.MaxConnectionsPerIp),
            GlobalConnections = Clamp(globalConnections, BuiltInMailFloors.MaxConnectionsGlobal),
            MaxSession = Clamp(maxSession, BuiltInMailFloors.ImapMaxSession),
            IdleCap = Clamp(idleCap, BuiltInMailFloors.ImapIdleCap),
            IdleMax = Clamp(idleMax, BuiltInMailFloors.ImapIdleMax),
            WriteTimeout = Clamp(writeTimeout, BuiltInMailFloors.ImapWriteTimeout),
            PartialCommandWait = Clamp(partialCommandWait, BuiltInMailFloors.ImapPartialCommandWait),
            IdlePoll = Clamp(idlePoll, TimeSpan.FromSeconds(20)),
            MaxFetchMessages = fetch,
            MaxFetchBodies = Math.Min(fetch, BuiltInMailFloors.ImapMaxFetchBodies),
            MaxFetchStructures = Math.Min(fetch, BuiltInMailFloors.ImapMaxFetchStructures),
        };
    }

    private static int Clamp(int value, int floor) => value <= 0 ? floor : Math.Min(value, floor);

    private static TimeSpan Clamp(TimeSpan? value, TimeSpan floor) => value is { } v && v > TimeSpan.Zero && v < floor ? v : floor;
}
