using System.Net;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>Which of the two SMTP listeners an options record describes.</summary>
public enum MailListenerRole
{
    /// <summary>Port 25: accepts mail for local mailboxes only, never offers AUTH, offers STARTTLS.</summary>
    Receive,

    /// <summary>Port 587: authenticated, TLS-only, From forced to the authenticated mailbox.</summary>
    Submission,
}

/// <summary>The hard limits of doc 22. Settings may tighten them and never loosen them.</summary>
public static class BuiltInMailFloors
{
    /// <summary>The absolute message size cap (the Cloudflare ceiling, doc 22 settings table): 25 MiB.</summary>
    public const long MaxMessageBytesCap = 25L * 1024 * 1024;

    /// <summary>RFC 5321 and 2822 line cap, in bytes, excluding the CRLF.</summary>
    public const int MaxLineBytes = 998;

    /// <summary>Commands one connection may send before it is closed.</summary>
    public const int MaxCommandsPerConnection = 100;

    /// <summary>Failed AUTH attempts before the connection closes.</summary>
    public const int MaxFailedAuthPerConnection = 5;

    /// <summary>Recipients per message.</summary>
    public const int MaxRecipients = 100;

    /// <summary>How long the server waits for the next command.</summary>
    public static readonly TimeSpan CommandWait = TimeSpan.FromSeconds(60);

    /// <summary>Failed logins per client address per hour (the shipped default; settings may only lower it).</summary>
    public const int MaxAuthFailuresPerIpHour = 10;

    /// <summary>Open connections per client address (the shipped default; settings may only lower it).</summary>
    public const int MaxConnectionsPerIp = 10;

    /// <summary>Open connections across all clients and all listeners.</summary>
    public const int MaxConnectionsGlobal = 200;

    /// <summary>IMAP: longest command line, in bytes, excluding the CRLF.</summary>
    public const int ImapMaxLineBytes = 8192;

    /// <summary>IMAP: largest literal accepted (LOGIN and SEARCH only). A larger one is refused before any byte of it is read.</summary>
    public const int ImapMaxLiteralBytes = 4096;

    /// <summary>IMAP: failed (tagged NO or BAD) commands before the connection closes.</summary>
    public const int ImapMaxFailedCommands = 100;

    /// <summary>IMAP: longest a session lasts, whatever the client does.</summary>
    public static readonly TimeSpan ImapMaxSession = TimeSpan.FromMinutes(30);

    /// <summary>IMAP: longest the server waits for the next command from a quiet client.</summary>
    public static readonly TimeSpan ImapIdleCap = TimeSpan.FromMinutes(29);

    /// <summary>IMAP: longest one IDLE lasts.</summary>
    public static readonly TimeSpan ImapIdleMax = TimeSpan.FromMinutes(30);

    /// <summary>IMAP: longest a write may block before the connection is dropped.</summary>
    public static readonly TimeSpan ImapWriteTimeout = TimeSpan.FromSeconds(60);

    /// <summary>IMAP: longest the rest of a line or literal may take once its first byte arrived.</summary>
    public static readonly TimeSpan ImapPartialCommandWait = TimeSpan.FromSeconds(60);

    /// <summary>IMAP: most messages one FETCH, STORE or SEARCH command may touch when it asks for no message body.</summary>
    public const int ImapMaxFetchMessages = 5000;

    /// <summary>IMAP: most messages one FETCH may touch when it asks for message bodies (each one is read whole into memory).</summary>
    public const int ImapMaxFetchBodies = 50;

    /// <summary>
    /// IMAP: most messages one FETCH may touch when it asks for ENVELOPE or BODYSTRUCTURE and for no message text (each one is read
    /// and parsed, then dropped, so a mail client can list a screenful of messages in one command).
    /// </summary>
    public const int ImapMaxFetchStructures = 200;

    /// <summary>IMAP: most messages a SELECT keeps in the session's view. When a folder holds more, the newest are kept.</summary>
    public const int ImapMaxViewMessages = 100_000;

    /// <summary>IMAP: most messages SEARCH SUBJECT reads headers of in one command. More candidates answer NO.</summary>
    public const int ImapMaxHeaderScan = 200;

    /// <summary>IMAP: the default port (implicit TLS; there is no plaintext IMAP listener).</summary>
    public const int ImapDefaultPort = 993;
}

/// <summary>
/// One listener's settings after they were clamped to the floors. Build it with <see cref="Create"/>: it never returns a record that
/// loosens a floor, whatever the caller passed.
/// </summary>
public sealed record BuiltInListenerOptions
{
    private BuiltInListenerOptions()
    {
    }

    /// <summary>Receive (25) or submission (587).</summary>
    public MailListenerRole Role { get; init; }

    /// <summary>The address to bind. Loopback unless the wide bind was approved.</summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>The TCP port. 0 asks the OS for a free one (tests).</summary>
    public int Port { get; init; }

    /// <summary>Largest accepted message, at most <see cref="BuiltInMailFloors.MaxMessageBytesCap"/>.</summary>
    public long MaxMessageBytes { get; init; }

    /// <summary>Largest line, at most <see cref="BuiltInMailFloors.MaxLineBytes"/>.</summary>
    public int MaxLineBytes { get; init; }

    /// <summary>Commands per connection, at most <see cref="BuiltInMailFloors.MaxCommandsPerConnection"/>.</summary>
    public int MaxCommandsPerConnection { get; init; }

    /// <summary>Recipients per message, at most <see cref="BuiltInMailFloors.MaxRecipients"/>.</summary>
    public int MaxRecipients { get; init; }

    /// <summary>Failed AUTH attempts per connection, at most <see cref="BuiltInMailFloors.MaxFailedAuthPerConnection"/>.</summary>
    public int MaxFailedAuthPerConnection { get; init; }

    /// <summary>Failed logins per client address in the window.</summary>
    public int AuthFailuresPerIpPerHour { get; init; }

    /// <summary>Open connections per client address on this listener.</summary>
    public int ConnectionsPerIp { get; init; }

    /// <summary>Open connections across all listeners, at most <see cref="BuiltInMailFloors.MaxConnectionsGlobal"/>.</summary>
    public int GlobalConnections { get; init; }

    /// <summary>Time to wait for the next command, at most <see cref="BuiltInMailFloors.CommandWait"/>.</summary>
    public TimeSpan CommandWait { get; init; }

    /// <summary>
    /// Builds options clamped to the floors. Each value that is zero, negative or above its floor is replaced by the floor (or, for
    /// the message size, by the cap), so a bad setting makes the server stricter or equal to the default and never looser.
    /// </summary>
    public static BuiltInListenerOptions Create(
        MailListenerRole role,
        IPAddress address,
        int port,
        long maxMessageBytes,
        int maxRecipients = BuiltInMailFloors.MaxRecipients,
        int authFailuresPerIpPerHour = BuiltInMailFloors.MaxAuthFailuresPerIpHour,
        int connectionsPerIp = BuiltInMailFloors.MaxConnectionsPerIp,
        int globalConnections = BuiltInMailFloors.MaxConnectionsGlobal,
        int maxCommandsPerConnection = BuiltInMailFloors.MaxCommandsPerConnection,
        TimeSpan? commandWait = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new BuiltInListenerOptions
        {
            Role = role,
            Address = address,
            Port = port is >= 0 and <= 65535 ? port : throw new ArgumentOutOfRangeException(nameof(port)),
            MaxMessageBytes = maxMessageBytes <= 0 ? BuiltInMailFloors.MaxMessageBytesCap : Math.Min(maxMessageBytes, BuiltInMailFloors.MaxMessageBytesCap),
            MaxLineBytes = BuiltInMailFloors.MaxLineBytes,
            MaxCommandsPerConnection = Clamp(maxCommandsPerConnection, BuiltInMailFloors.MaxCommandsPerConnection),
            MaxRecipients = Clamp(maxRecipients, BuiltInMailFloors.MaxRecipients),
            MaxFailedAuthPerConnection = BuiltInMailFloors.MaxFailedAuthPerConnection,
            AuthFailuresPerIpPerHour = Clamp(authFailuresPerIpPerHour, BuiltInMailFloors.MaxAuthFailuresPerIpHour),
            ConnectionsPerIp = Clamp(connectionsPerIp, BuiltInMailFloors.MaxConnectionsPerIp),
            GlobalConnections = Clamp(globalConnections, BuiltInMailFloors.MaxConnectionsGlobal),
            CommandWait = commandWait is { } wait && wait > TimeSpan.Zero && wait < BuiltInMailFloors.CommandWait ? wait : BuiltInMailFloors.CommandWait,
        };
    }

    private static int Clamp(int value, int floor) => value <= 0 ? floor : Math.Min(value, floor);
}
