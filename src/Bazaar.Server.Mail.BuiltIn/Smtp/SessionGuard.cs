using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.Protocol;

namespace Bazaar.Server.Mail.BuiltIn.Smtp;

/// <summary>
/// Per-session rules the SMTP engine does not enforce itself: at most N commands per connection (bad ones count too), at most N
/// recipients per message, no PROXY command, no AUTH on the receive listener, and nothing but the greeting and STARTTLS before TLS on
/// submission. A violation answers with a fixed reply and, for the connection caps, closes the connection.
/// </summary>
internal sealed class SessionGuard(BuiltInListenerOptions options, ILogger logger)
{
    /// <summary>Property key on the session context for the guard's per-session state.</summary>
    public const string StateKey = "bazaar.mail.guard";

    /// <summary>Attaches the rules to one new session. Call it from the engine's session-created event.</summary>
    public void Attach(ISessionContext context)
    {
        var state = new State();
        context.Properties[StateKey] = state;
        context.CommandExecuting += (_, e) => OnCommand(context, state, e.Command);
        context.ResponseException += (_, _) => Count(context, state, closeSilently: true);
    }

    /// <summary>Counts a command; closes the connection when the cap is passed.</summary>
    private void Count(ISessionContext context, State state, bool closeSilently)
    {
        if (Interlocked.Increment(ref state.Commands) <= options.MaxCommandsPerConnection)
        {
            return;
        }

        logger.CommandCapReached(context.SessionId);
        CloseConnection(context);
        if (!closeSilently)
        {
            throw Reply(421, "4.7.0 Too many commands, closing the connection", quit: true);
        }
    }

    private void OnCommand(ISessionContext context, State state, SmtpCommand command)
    {
        Count(context, state, closeSilently: false);

        switch (command)
        {
            case ProxyCommand:
                throw Reply(502, "5.5.1 Command not implemented");

            case AuthCommand when options.Role == MailListenerRole.Receive:
                // Port 25 never accepts a login: credentials are not sent to a listener that takes mail from anyone.
                throw Reply(502, "5.5.1 Authentication is not available on this port");

            case MailCommand:
                state.Recipients = 0;
                break;

            case RsetCommand:
                state.Recipients = 0;
                break;

            case RcptCommand when ++state.Recipients > options.MaxRecipients:
                throw Reply(452, "4.5.3 Too many recipients");
        }

        if (options.Role == MailListenerRole.Submission && !context.Pipe.IsSecure && !AllowedBeforeTls(command))
        {
            throw Reply(530, "5.7.0 Must issue a STARTTLS command first");
        }
    }

    private static bool AllowedBeforeTls(SmtpCommand command) =>
        command is EhloCommand or HeloCommand or StartTlsCommand or NoopCommand or QuitCommand or RsetCommand;

    /// <summary>Closes the client connection of a session now.</summary>
    internal static void CloseConnection(ISessionContext context)
    {
        if (context.Properties.TryGetValue(Net.GuardedListenerFactory.PipeKey, out var pipe) && pipe is Net.GuardedDuplexPipe guarded)
        {
            guarded.Abort();
        }
    }

    /// <summary>A reply the engine sends as the answer to the command in flight.</summary>
    internal static SmtpResponseException Reply(int code, string text, bool quit = false) =>
        new(new SmtpResponse((SmtpReplyCode)code, text), quit);

    private sealed class State
    {
        public int Commands;
        public int Recipients;
    }
}
