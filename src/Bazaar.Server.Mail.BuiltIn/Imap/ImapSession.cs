using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>What a session needs from the rest of the server. The limiters are the ones SMTP uses, so both protocols count together.</summary>
internal sealed record ImapServices(
    IMailboxStore Store,
    IMailboxReadStore ReadStore,
    IMailboxAuthenticator Authenticator,
    ConnectionGate Gate,
    AuthFailureLimiter AuthLimiter,
    ILogger Logger,
    IImapMessageStructureReader? StructureReader = null,
    IImapMessagePartReader? PartReader = null);

/// <summary>
/// One IMAP connection (doc 22, WP9 IMAP read side). It speaks the read side only: CAPABILITY, NOOP, LOGOUT, LOGIN, AUTHENTICATE
/// PLAIN, LIST, LSUB, STATUS, SELECT, EXAMINE, FETCH, SEARCH, STORE, EXPUNGE, CLOSE, IDLE and the UID forms. Everything else
/// answers NO; a syntax error answers BAD. The session serves exactly one mailbox, the authenticated one: every store call passes that
/// mailbox id, there is no namespace and no other folder. It never throws out of <see cref="RunAsync"/>.
/// </summary>
internal sealed class ImapSession
{
    private static readonly string[] _folderNames = ["INBOX", "Sent"];

    private readonly ImapListenerOptions _options;
    private readonly ImapServices _services;
    private readonly bool _tls;
    private readonly IPAddress? _remote;
    private readonly ImapReader _reader;
    private readonly ImapWriter _writer;
    private readonly Guid _id = Guid.NewGuid();

    private BuiltInMailbox? _mailbox;
    private MailFolder? _selected;
    private bool _readOnly;
    private List<MailMessageSummary> _view = [];
    private int _failedCommands;
    private int _failedLogins;
    private bool _closing;

    public ImapSession(Stream stream, bool tlsEstablished, ImapListenerOptions options, ImapServices services, IPAddress? remote)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        _options = options;
        _services = services;
        _tls = tlsEstablished;
        _remote = remote;
        _reader = new ImapReader(stream, options.MaxLineBytes, options.PartialCommandWait);
        _writer = new ImapWriter(stream, options.WriteTimeout);
    }

    /// <summary>The most bytes the input buffer ever held. Tests check it stays inside the fixed buffer.</summary>
    public int PeakInputBuffered => _reader.PeakBuffered;

    /// <summary>The fixed size of the input buffer.</summary>
    public int InputCapacity => _reader.Capacity;

    /// <summary>Serves the connection until it ends. Never throws.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        session.CancelAfter(_options.MaxSession);
        var token = session.Token;
        try
        {
            _writer.Line($"* OK [CAPABILITY {Capabilities()}] Bazaar IMAP ready");
            await _writer.FlushAsync(token).ConfigureAwait(false);
            while (!_closing)
            {
                var request = await ReadRequestAsync(token).ConfigureAwait(false);
                if (request is null)
                {
                    break;
                }

                await DispatchAsync(request, token).ConfigureAwait(false);
                await _writer.FlushAsync(token).ConfigureAwait(false);
            }

            await _writer.FlushAsync(token).ConfigureAwait(false);
        }
        catch (ImapLineTooLongException)
        {
            await TryByeAsync("Command line too long").ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TryByeAsync("Session time limit reached").ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await TryByeAsync("Timeout").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // IO errors, TLS errors and anything unexpected end the session; nothing propagates to the listener.
            var error = ex.GetType().Name;
            _services.Logger.SessionError(error);
        }
    }

    private string Capabilities() => _tls
        ? (_mailbox is null ? "IMAP4rev1 AUTH=PLAIN SASL-IR LITERAL- IDLE" : "IMAP4rev1 LITERAL- IDLE")
        : "IMAP4rev1 LOGINDISABLED";

    private async Task TryByeAsync(string text)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _writer.Line("* BYE " + text);
            await _writer.FlushAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or TimeoutException or AuthenticationException)
        {
            // The peer is gone.
        }
    }

    // ---- Reading a command (with the literals of LOGIN and SEARCH) ----

    private sealed record Request(string Tag, string Command, string Args);

    private async Task<Request?> ReadRequestAsync(CancellationToken ct)
    {
        var builder = new StringBuilder();
        var literals = 0;
        string? tag = null;
        string? command = null;
        while (true)
        {
            var line = await _reader.ReadLineAsync(builder.Length == 0 ? _options.IdleCap : _options.PartialCommandWait, ct).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (ImapSyntax.HasControlCharacters(line))
            {
                await FailAsync(tag ?? "*", "BAD", null, "Invalid character in command", ct).ConfigureAwait(false);
                return await NextAfterErrorAsync(ct).ConfigureAwait(false);
            }

            var hasLiteral = ImapSyntax.TryFindLiteral(line, out var head, out var length, out var nonSync);
            builder.Append(hasLiteral ? head : line);
            if (builder.Length > ImapSyntax.MaxCommandChars)
            {
                await FailAsync(tag ?? "*", "BAD", null, "Command too long", ct).ConfigureAwait(false);
                _closing = true;
                return null;
            }

            if (tag is null)
            {
                if (!ImapSyntax.TrySplitHead(builder.ToString(), out var t, out var c, out _) || !ImapSyntax.IsValidTag(t))
                {
                    await FailAsync("*", "BAD", null, "Invalid tag or command", ct).ConfigureAwait(false);
                    if (hasLiteral && nonSync)
                    {
                        _closing = true;
                        return null;
                    }

                    return await NextAfterErrorAsync(ct).ConfigureAwait(false);
                }

                tag = t;
                command = c;
            }

            if (!hasLiteral)
            {
                break;
            }

            // A literal: only LOGIN and SEARCH take one, never more than the caps allow.
            if (!LiteralAllowed(command!, builder.ToString()) || ++literals > ImapSyntax.MaxLiteralsPerCommand)
            {
                if (IsWriteCommand(command!))
                {
                    await FailAsync(tag, "NO", "CANNOT", _readOnlyText, ct).ConfigureAwait(false);
                }
                else
                {
                    await FailAsync(tag, "BAD", null, "Literal not allowed for this command", ct).ConfigureAwait(false);
                }

                if (nonSync)
                {
                    // The client is already sending the bytes; there is no safe way to skip them.
                    _closing = true;
                    return null;
                }

                return await NextAfterErrorAsync(ct).ConfigureAwait(false);
            }

            if (length > _options.MaxLiteralBytes)
            {
                await FailAsync(tag, "NO", "TOOBIG", "Literal too large", ct).ConfigureAwait(false);
                if (nonSync)
                {
                    _closing = true;
                    return null;
                }

                return await NextAfterErrorAsync(ct).ConfigureAwait(false);
            }

            if (!nonSync)
            {
                _writer.Line("+ Ready for literal data");
                await _writer.FlushAsync(ct).ConfigureAwait(false);
            }

            var bytes = await _reader.ReadExactAsync((int)length, ct).ConfigureAwait(false);
            var quoted = ImapSyntax.QuoteLiteral(bytes);
            if (quoted is null)
            {
                await FailAsync(tag, "BAD", null, "Invalid literal", ct).ConfigureAwait(false);
                return await NextAfterErrorAsync(ct).ConfigureAwait(false);
            }

            builder.Append(quoted);
        }

        _ = ImapSyntax.TrySplitHead(builder.ToString(), out var finalTag, out var finalCommand, out var rest);
        return new Request(finalTag, finalCommand, rest);
    }

    /// <summary>After a rejected command the loop continues with the next line (or ends when the failure cap closed the session).</summary>
    private async Task<Request?> NextAfterErrorAsync(CancellationToken ct)
    {
        await _writer.FlushAsync(ct).ConfigureAwait(false);
        return _closing ? null : await ReadRequestAsync(ct).ConfigureAwait(false);
    }

    private const string _readOnlyText = "This server is read-only for mail: no folder or message can be created, copied, moved, renamed or deleted";

    private static bool IsWriteCommand(string command) =>
        command is "APPEND" or "COPY" or "MOVE" or "CREATE" or "DELETE" or "RENAME" or "SUBSCRIBE" or "UNSUBSCRIBE";

    private static bool LiteralAllowed(string command, string soFar)
    {
        if (command is "LOGIN" or "SEARCH")
        {
            return true;
        }

        return command == "UID" && ImapSyntax.TrySplitHead(soFar, out _, out _, out var rest)
            && rest.StartsWith("SEARCH", StringComparison.OrdinalIgnoreCase);
    }

    // ---- Replies ----

    private Task CompleteAsync(string tag, string status, string? code, string text, CancellationToken ct)
    {
        if (status != "OK" && ++_failedCommands >= _options.MaxFailedCommands)
        {
            // The goodbye goes first, so the client reads it before the last reply.
            _services.Logger.ImapTooManyFailedCommands(_id);
            _writer.Line("* BYE Too many failed commands");
            _closing = true;
        }

        _writer.Line($"{tag} {status}{(code is null ? string.Empty : " [" + code + "]")} {text}");
        return Task.CompletedTask;
    }

    private Task OkAsync(string tag, string text, CancellationToken ct, string? code = null) => CompleteAsync(tag, "OK", code, text, ct);

    private Task FailAsync(string tag, string status, string? code, string text, CancellationToken ct) => CompleteAsync(tag, status, code, text, ct);

    // ---- Dispatch ----

    private async Task DispatchAsync(Request request, CancellationToken ct)
    {
        try
        {
            switch (request.Command)
            {
                case "CAPABILITY":
                    _writer.Line("* CAPABILITY " + Capabilities());
                    await OkAsync(request.Tag, "CAPABILITY completed", ct).ConfigureAwait(false);
                    break;
                case "NOOP":
                    await NoopAsync(request, ct).ConfigureAwait(false);
                    break;
                case "LOGOUT":
                    _writer.Line("* BYE Logging out");
                    await OkAsync(request.Tag, "LOGOUT completed", ct).ConfigureAwait(false);
                    _closing = true;
                    break;
                case "LOGIN":
                    await LoginAsync(request, ct).ConfigureAwait(false);
                    break;
                case "AUTHENTICATE":
                    await AuthenticateAsync(request, ct).ConfigureAwait(false);
                    break;
                case "LIST" or "LSUB":
                    await ListAsync(request, ct).ConfigureAwait(false);
                    break;
                case "STATUS":
                    await StatusAsync(request, ct).ConfigureAwait(false);
                    break;
                case "SELECT" or "EXAMINE":
                    await SelectAsync(request, ct).ConfigureAwait(false);
                    break;
                case "FETCH":
                    await FetchAsync(request, request.Args, byUid: false, ct).ConfigureAwait(false);
                    break;
                case "SEARCH":
                    await SearchAsync(request, request.Args, byUid: false, ct).ConfigureAwait(false);
                    break;
                case "STORE":
                    await StoreAsync(request, request.Args, byUid: false, ct).ConfigureAwait(false);
                    break;
                case "UID":
                    await UidAsync(request, ct).ConfigureAwait(false);
                    break;
                case "EXPUNGE":
                    await ExpungeAsync(request, ct).ConfigureAwait(false);
                    break;
                case "CLOSE":
                    await CloseAsync(request, ct).ConfigureAwait(false);
                    break;
                case "IDLE":
                    await IdleAsync(request, ct).ConfigureAwait(false);
                    break;
                case "APPEND" or "COPY" or "MOVE" or "CREATE" or "DELETE" or "RENAME" or "SUBSCRIBE" or "UNSUBSCRIBE":
                    await FailAsync(request.Tag, "NO", "CANNOT", _readOnlyText, ct).ConfigureAwait(false);
                    break;
                case "STARTTLS":
                    await FailAsync(request.Tag, "NO", "CANNOT", "STARTTLS is not offered: this port is TLS from the first byte", ct).ConfigureAwait(false);
                    break;
                default:
                    await FailAsync(request.Tag, "NO", "CANNOT", "Command not supported", ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or TimeoutException or ObjectDisposedException or AuthenticationException))
        {
            // A store or authenticator failure: tell the client to retry, say nothing about why.
            var error = ex.GetType().Name;
            _services.Logger.ImapCommandFailed(error);
            await FailAsync(request.Tag, "NO", "UNAVAILABLE", "Temporary failure, try again later", ct).ConfigureAwait(false);
        }
    }

    private async Task<BuiltInMailbox?> NeedAuthenticatedAsync(Request request, CancellationToken ct)
    {
        if (_mailbox is not null)
        {
            return _mailbox;
        }

        await FailAsync(request.Tag, "BAD", null, "Authenticate first", ct).ConfigureAwait(false);
        return null;
    }

    private async Task<bool> NeedSelectedAsync(Request request, CancellationToken ct)
    {
        if (_mailbox is null)
        {
            await FailAsync(request.Tag, "BAD", null, "Authenticate first", ct).ConfigureAwait(false);
            return false;
        }

        if (_selected is null)
        {
            await FailAsync(request.Tag, "BAD", null, "Select a folder first", ct).ConfigureAwait(false);
            return false;
        }

        return true;
    }

    // ---- Authentication ----

    private async Task LoginAsync(Request request, CancellationToken ct)
    {
        if (!_tls)
        {
            await FailAsync(request.Tag, "NO", "PRIVACYREQUIRED", "Login is only accepted over TLS", ct).ConfigureAwait(false);
            return;
        }

        if (_mailbox is not null)
        {
            await FailAsync(request.Tag, "BAD", null, "Already authenticated", ct).ConfigureAwait(false);
            return;
        }

        var tokens = new ImapTokenizer(request.Args);
        if (!tokens.TryReadString(out var user, maxLength: 320) || !tokens.TryReadString(out var password, maxLength: 256) || !tokens.AtEnd)
        {
            await FailAsync(request.Tag, "BAD", null, "LOGIN needs a user name and a password", ct).ConfigureAwait(false);
            return;
        }

        await FinishLoginAsync(request, user, password, ct).ConfigureAwait(false);
    }

    private async Task AuthenticateAsync(Request request, CancellationToken ct)
    {
        if (!_tls)
        {
            await FailAsync(request.Tag, "NO", "PRIVACYREQUIRED", "Authentication is only accepted over TLS", ct).ConfigureAwait(false);
            return;
        }

        if (_mailbox is not null)
        {
            await FailAsync(request.Tag, "BAD", null, "Already authenticated", ct).ConfigureAwait(false);
            return;
        }

        var tokens = new ImapTokenizer(request.Args);
        if (!tokens.TryReadWord(out var mechanism, 32))
        {
            await FailAsync(request.Tag, "BAD", null, "AUTHENTICATE needs a mechanism", ct).ConfigureAwait(false);
            return;
        }

        if (!mechanism.Equals("PLAIN", StringComparison.OrdinalIgnoreCase))
        {
            await FailAsync(request.Tag, "NO", "CANNOT", "Only PLAIN is supported", ct).ConfigureAwait(false);
            return;
        }

        string response;
        if (tokens.AtEnd)
        {
            _writer.Line("+ ");
            await _writer.FlushAsync(ct).ConfigureAwait(false);
            var line = await _reader.ReadLineAsync(_options.PartialCommandWait, ct).ConfigureAwait(false);
            if (line is null)
            {
                _closing = true;
                return;
            }

            response = line.Trim();
        }
        else
        {
            tokens.TryReadWord(out response!, 1100);
        }

        if (response == "*")
        {
            await FailAsync(request.Tag, "BAD", null, "Authentication cancelled", ct).ConfigureAwait(false);
            return;
        }

        if (!TryDecodePlain(response, out var user, out var password))
        {
            await FailAsync(request.Tag, "BAD", null, "Invalid authentication data", ct).ConfigureAwait(false);
            return;
        }

        await FinishLoginAsync(request, user, password, ct).ConfigureAwait(false);
    }

    /// <summary>Decodes <c>authzid NUL authcid NUL password</c>. The authorisation identity must be empty or the same as the login.</summary>
    private static bool TryDecodePlain(string response, out string user, out string password)
    {
        user = password = string.Empty;
        if (response.Length > 1100)
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(response);
        }
        catch (FormatException)
        {
            return false;
        }

        var parts = new UTF8Encoding(false, false).GetString(bytes).Split('\0');
        if (parts.Length != 3 || (parts[0].Length > 0 && !string.Equals(parts[0], parts[1], StringComparison.Ordinal)))
        {
            return false;
        }

        user = parts[1];
        password = parts[2];
        return user.Length is > 0 and <= 320 && password.Length <= 256;
    }

    private async Task FinishLoginAsync(Request request, string user, string password, CancellationToken ct)
    {
        var mailbox = await VerifyAsync(user, password, ct).ConfigureAwait(false);
        if (mailbox is not null)
        {
            _mailbox = mailbox;
            _writer.Line($"{request.Tag} OK [CAPABILITY {Capabilities()}] Logged in");
            return;
        }

        if (++_failedLogins >= _options.MaxFailedAuthPerConnection)
        {
            _services.Logger.TooManyFailedLogins(_id);
            _writer.Line("* BYE Too many failed logins");
            _closing = true;
        }

        await FailAsync(request.Tag, "NO", "AUTHENTICATIONFAILED", "Authentication failed", ct).ConfigureAwait(false);
    }

    /// <summary>Checks a login the way submission does: blocked addresses are not asked, failures are counted, and nothing says why.</summary>
    private async Task<BuiltInMailbox?> VerifyAsync(string user, string password, CancellationToken ct)
    {
        if (_remote is not null && _services.AuthLimiter.IsBlocked(_remote))
        {
            return null;
        }

        MailboxAuthResult result;
        try
        {
            result = await _services.Authenticator.VerifyAsync(new MailboxAuthAttempt(user, password, _remote), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _services.Logger.AuthenticatorFailed(ex);
            result = MailboxAuthResult.Denied;
        }

        if (result.Mailbox is { } granted)
        {
            try
            {
                var local = await _services.Store.FindDeliverableAsync(granted.Domain.ToLowerInvariant(), granted.LocalPart.ToLowerInvariant(), ct).ConfigureAwait(false);
                if (local is not null)
                {
                    return local;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _services.Logger.LoginLookupFailed(ex);
            }
        }

        if (_remote is not null)
        {
            _services.AuthLimiter.RecordFailure(_remote);
        }

        return null;
    }

    // ---- Folders ----

    private static bool TryResolveFolder(string name, out MailFolder folder)
    {
        if (name.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
        {
            folder = MailFolder.Inbox;
            return true;
        }

        if (name.Equals("Sent", StringComparison.OrdinalIgnoreCase))
        {
            folder = MailFolder.Sent;
            return true;
        }

        folder = default;
        return false;
    }

    private static string FolderName(MailFolder folder) => folder == MailFolder.Inbox ? "INBOX" : "Sent";

    private async Task ListAsync(Request request, CancellationToken ct)
    {
        if (await NeedAuthenticatedAsync(request, ct).ConfigureAwait(false) is null)
        {
            return;
        }

        var tokens = new ImapTokenizer(request.Args);
        if (!tokens.TryReadString(out var reference, true, 256) || !tokens.TryReadString(out var pattern, true, 256) || !tokens.AtEnd)
        {
            await FailAsync(request.Tag, "BAD", null, $"{request.Command} needs a reference and a pattern", ct).ConfigureAwait(false);
            return;
        }

        var verb = request.Command;
        if (pattern.Length == 0)
        {
            _writer.Line($"* {verb} (\\Noselect) \"/\" \"\"");
        }
        else
        {
            var full = reference + pattern;
            foreach (var name in _folderNames)
            {
                if (Glob(full, name))
                {
                    _writer.Line($"* {verb} (\\HasNoChildren) \"/\" {name}");
                }
            }
        }

        await OkAsync(request.Tag, $"{verb} completed", ct).ConfigureAwait(false);
    }

    /// <summary><c>*</c> and <c>%</c> match any run of characters (folder names hold no hierarchy). Without case.</summary>
    internal static bool Glob(string pattern, string name)
    {
        int p = 0, n = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && pattern[p] is '*' or '%')
            {
                star = p++;
                mark = n;
            }
            else if (p < pattern.Length && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))
            {
                p++;
                n++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                n = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] is '*' or '%')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private async Task StatusAsync(Request request, CancellationToken ct)
    {
        if (await NeedAuthenticatedAsync(request, ct).ConfigureAwait(false) is not { } mailbox)
        {
            return;
        }

        var tokens = new ImapTokenizer(request.Args);
        var rest = string.Empty;
        if (!tokens.TryReadString(out var name, maxLength: 256) || (rest = tokens.ReadRest()).Length < 2 || rest[0] != '(' || rest[^1] != ')')
        {
            await FailAsync(request.Tag, "BAD", null, "STATUS needs a folder and a list of items", ct).ConfigureAwait(false);
            return;
        }

        var wanted = rest[1..^1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToUpperInvariant()).ToList();
        if (wanted.Count is 0 or > 8 || wanted.Any(w => w is not ("MESSAGES" or "RECENT" or "UIDNEXT" or "UIDVALIDITY" or "UNSEEN")))
        {
            await FailAsync(request.Tag, "BAD", null, "Unknown STATUS item", ct).ConfigureAwait(false);
            return;
        }

        if (!TryResolveFolder(name, out var folder))
        {
            await FailAsync(request.Tag, "NO", "NONEXISTENT", "No such folder", ct).ConfigureAwait(false);
            return;
        }

        var status = await _services.ReadStore.GetStatusAsync(mailbox.Id, folder, ct).ConfigureAwait(false);
        var parts = wanted.Distinct().Select(w => w switch
        {
            "MESSAGES" => "MESSAGES " + status.Messages.ToString(CultureInfo.InvariantCulture),
            "RECENT" => "RECENT 0",
            "UIDNEXT" => "UIDNEXT " + status.UidNext.ToString(CultureInfo.InvariantCulture),
            "UIDVALIDITY" => "UIDVALIDITY " + status.UidValidity.ToString(CultureInfo.InvariantCulture),
            _ => "UNSEEN " + status.Unseen.ToString(CultureInfo.InvariantCulture),
        });
        _writer.Line($"* STATUS {FolderName(folder)} ({string.Join(' ', parts)})");
        await OkAsync(request.Tag, "STATUS completed", ct).ConfigureAwait(false);
    }

    private async Task SelectAsync(Request request, CancellationToken ct)
    {
        if (await NeedAuthenticatedAsync(request, ct).ConfigureAwait(false) is not { } mailbox)
        {
            return;
        }

        // Selecting (even a failed select) leaves the previous folder.
        _selected = null;
        _view = [];
        var tokens = new ImapTokenizer(request.Args);
        if (!tokens.TryReadString(out var name, maxLength: 256) || !tokens.AtEnd)
        {
            await FailAsync(request.Tag, "BAD", null, $"{request.Command} needs a folder", ct).ConfigureAwait(false);
            return;
        }

        if (!TryResolveFolder(name, out var folder))
        {
            await FailAsync(request.Tag, "NO", "NONEXISTENT", "No such folder", ct).ConfigureAwait(false);
            return;
        }

        var status = await _services.ReadStore.GetStatusAsync(mailbox.Id, folder, ct).ConfigureAwait(false);
        var list = await _services.ReadStore.ListAsync(mailbox.Id, folder, BuiltInMailFloors.ImapMaxViewMessages, ct).ConfigureAwait(false);
        _view = [.. list];
        _selected = folder;
        _readOnly = request.Command == "EXAMINE";

        _writer.Line("* FLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)");
        _writer.Line($"* {_view.Count} EXISTS");
        _writer.Line("* 0 RECENT");
        var firstUnseen = _view.FindIndex(m => (m.Flags & MailMarks.Seen) == 0);
        if (firstUnseen >= 0)
        {
            _writer.Line($"* OK [UNSEEN {firstUnseen + 1}] First unseen message");
        }

        _writer.Line($"* OK [UIDVALIDITY {status.UidValidity}] UIDs valid");
        _writer.Line($"* OK [UIDNEXT {status.UidNext}] Predicted next UID");
        _writer.Line(_readOnly
            ? "* OK [PERMANENTFLAGS ()] No permanent flags in a read-only folder"
            : "* OK [PERMANENTFLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)] Flags permitted");
        await OkAsync(request.Tag, $"{request.Command} completed", ct, _readOnly ? "READ-ONLY" : "READ-WRITE").ConfigureAwait(false);
    }

    private async Task CloseAsync(Request request, CancellationToken ct)
    {
        if (!await NeedSelectedAsync(request, ct).ConfigureAwait(false))
        {
            return;
        }

        if (!_readOnly)
        {
            await _services.ReadStore.ExpungeAsync(_mailbox!.Id, _selected!.Value, ct).ConfigureAwait(false);
        }

        _selected = null;
        _view = [];
        await OkAsync(request.Tag, "CLOSE completed", ct).ConfigureAwait(false);
    }

    // ---- Changes made by others and by this session ----

    /// <summary>Reloads the view and reports what changed: expunges first (highest sequence first is not needed, the numbers follow the running state), then the new count, then changed flags.</summary>
    private async Task RefreshAsync(CancellationToken ct)
    {
        if (_selected is null || _mailbox is null)
        {
            return;
        }

        var fresh = await _services.ReadStore.ListAsync(_mailbox.Id, _selected.Value, BuiltInMailFloors.ImapMaxViewMessages, ct).ConfigureAwait(false);
        var freshByUid = new Dictionary<long, MailMessageSummary>(fresh.Count);
        foreach (var message in fresh)
        {
            freshByUid[message.Uid] = message;
        }

        var kept = new List<MailMessageSummary>(_view.Count);
        var changed = new List<int>();
        var removed = 0;
        for (var i = 0; i < _view.Count; i++)
        {
            if (!freshByUid.TryGetValue(_view[i].Uid, out var now))
            {
                _writer.Line($"* {i + 1 - removed} EXPUNGE");
                removed++;
                continue;
            }

            if (now.Flags != _view[i].Flags)
            {
                changed.Add(kept.Count);
            }

            kept.Add(now);
        }

        var maxKnown = _view.Count > 0 ? _view[^1].Uid : 0;
        var added = 0;
        foreach (var message in fresh)
        {
            // New mail arrives in UID order; a message below the highest known UID (a late commit) waits for the next SELECT.
            if (message.Uid > maxKnown)
            {
                kept.Add(message);
                added++;
            }
        }

        if (added > 0)
        {
            _writer.Line($"* {kept.Count} EXISTS");
        }

        foreach (var index in changed)
        {
            _writer.Line($"* {index + 1} FETCH (UID {kept[index].Uid} FLAGS {ImapSyntax.FormatFlags(kept[index].Flags)})");
        }

        _view = kept;
        await _writer.FlushIfLargeAsync(ct).ConfigureAwait(false);
    }

    private async Task NoopAsync(Request request, CancellationToken ct)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        await OkAsync(request.Tag, "NOOP completed", ct).ConfigureAwait(false);
    }

    private async Task ExpungeAsync(Request request, CancellationToken ct)
    {
        if (!await NeedSelectedAsync(request, ct).ConfigureAwait(false))
        {
            return;
        }

        if (_readOnly)
        {
            await FailAsync(request.Tag, "NO", "READ-ONLY", "The folder is read-only", ct).ConfigureAwait(false);
            return;
        }

        var uids = await _services.ReadStore.ExpungeAsync(_mailbox!.Id, _selected!.Value, ct).ConfigureAwait(false);
        var gone = new HashSet<long>(uids);
        var kept = new List<MailMessageSummary>(_view.Count);
        var removed = 0;
        for (var i = 0; i < _view.Count; i++)
        {
            if (gone.Contains(_view[i].Uid))
            {
                _writer.Line($"* {i + 1 - removed} EXPUNGE");
                removed++;
                await _writer.FlushIfLargeAsync(ct).ConfigureAwait(false);
            }
            else
            {
                kept.Add(_view[i]);
            }
        }

        _view = kept;
        await OkAsync(request.Tag, "EXPUNGE completed", ct).ConfigureAwait(false);
    }

    // ---- UID forms ----

    private async Task UidAsync(Request request, CancellationToken ct)
    {
        var tokens = new ImapTokenizer(request.Args);
        if (!tokens.TryReadWord(out var sub, 16))
        {
            await FailAsync(request.Tag, "BAD", null, "UID needs a command", ct).ConfigureAwait(false);
            return;
        }

        var rest = tokens.ReadRest();
        switch (sub.ToUpperInvariant())
        {
            case "FETCH":
                await FetchAsync(request, rest, byUid: true, ct).ConfigureAwait(false);
                break;
            case "SEARCH":
                await SearchAsync(request, rest, byUid: true, ct).ConfigureAwait(false);
                break;
            case "STORE":
                await StoreAsync(request, rest, byUid: true, ct).ConfigureAwait(false);
                break;
            default:
                await FailAsync(request.Tag, "NO", "CANNOT", "UID command not supported", ct).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>The indexes of the view that a set names, or null when more than <paramref name="cap"/> match.</summary>
    private List<int>? Resolve(ImapSequenceSet set, bool byUid, int cap)
    {
        var matches = new List<int>();
        var starSeq = _view.Count;
        var starUid = _view.Count > 0 ? _view[^1].Uid : 0;
        for (var i = 0; i < _view.Count; i++)
        {
            var hit = byUid ? set.Contains(_view[i].Uid, starUid) : set.Contains(i + 1, starSeq);
            if (!hit)
            {
                continue;
            }

            if (matches.Count >= cap)
            {
                return null;
            }

            matches.Add(i);
        }

        return matches;
    }

    // ---- FETCH ----

    private async Task FetchAsync(Request request, string args, bool byUid, CancellationToken ct)
    {
        if (!await NeedSelectedAsync(request, ct).ConfigureAwait(false))
        {
            return;
        }

        var tokens = new ImapTokenizer(args);
        if (!tokens.TryReadWord(out var setText, 1024) || !ImapSequenceSet.TryParse(setText, out var set))
        {
            await FailAsync(request.Tag, "BAD", null, "Invalid message set", ct).ConfigureAwait(false);
            return;
        }

        var error = ImapFetchParser.TryParse(tokens.ReadRest(), out var items);
        if (error != ImapParseError.None)
        {
            await FailAsync(request.Tag, error == ImapParseError.Syntax ? "BAD" : "NO", error == ImapParseError.Syntax ? null : "CANNOT",
                error == ImapParseError.Syntax ? "Invalid FETCH items" : "That FETCH item is not supported", ct).ConfigureAwait(false);
            return;
        }

        // Numbered parts and MIME sections need the part reader (the MIME provider); without it they are not served.
        if (_services.PartReader is null && items.Any(i => i.Numbered || i.Section == SectionKind.Mime))
        {
            await FailAsync(request.Tag, "NO", "CANNOT", "Numbered message parts need the MIME provider, which is not installed", ct).ConfigureAwait(false);
            return;
        }

        var wantsBody = items.Any(i => i.Kind == FetchKind.Body);
        var wantsStructure = items.Any(i => i.Kind is FetchKind.Envelope or FetchKind.Structure);
        var matches = Resolve(set, byUid, wantsBody ? _options.MaxFetchBodies : wantsStructure ? _options.MaxFetchStructures : _options.MaxFetchMessages);
        if (matches is null)
        {
            await FailAsync(request.Tag, "NO", "LIMIT", "Too many messages in one command; ask for fewer", ct).ConfigureAwait(false);
            return;
        }

        foreach (var index in matches)
        {
            await WriteFetchAsync(index, items, byUid, ct).ConfigureAwait(false);
            await _writer.FlushIfLargeAsync(ct).ConfigureAwait(false);
        }

        await OkAsync(request.Tag, byUid ? "UID FETCH completed" : "FETCH completed", ct).ConfigureAwait(false);
    }

    private async Task WriteFetchAsync(int index, List<FetchItem> items, bool byUid, CancellationToken ct)
    {
        var message = _view[index];
        var hasFlagsItem = items.Any(i => i.Kind == FetchKind.Flags);
        var addFlags = false;

        // Reading a body without PEEK sets \Seen (not in a read-only folder), and the new flags are reported.
        if (!_readOnly && (message.Flags & MailMarks.Seen) == 0 && items.Any(i => i.Kind == FetchKind.Body && !i.Peek))
        {
            var flags = await _services.ReadStore.UpdateFlagsAsync(_mailbox!.Id, _selected!.Value, message.Uid, MailMarks.Seen, MailMarks.None, ct).ConfigureAwait(false);
            if (flags is { } updated)
            {
                message = message with { Flags = updated };
                _view[index] = message;
                addFlags = !hasFlagsItem;
            }
        }

        // Read the body once, even when several items ask for parts of it.
        byte[]? raw = null;
        if (items.Any(i => i.Kind is FetchKind.Body or FetchKind.Envelope or FetchKind.Structure))
        {
            raw = await _services.ReadStore.ReadAsync(_mailbox!.Id, _selected!.Value, message.Uid, ct).ConfigureAwait(false);
        }

        // The envelope and the body structure come from one parse of the message, made only when an item asks for one.
        ImapMessageStructure? structure = null;
        ImapMessageStructure Structure() => structure ??= ReadStructure(raw);

        // The numbered parts come from one more parse, again only when an item names a part.
        ImapPartMap? partMap = null;
        var partMapRead = false;
        ImapPartMap? PartMap()
        {
            if (!partMapRead)
            {
                partMapRead = true;
                partMap = ReadPartMap(raw);
            }

            return partMap;
        }

        _writer.Raw($"* {index + 1} FETCH (");
        var first = true;
        void Part(string text)
        {
            if (!first)
            {
                _writer.Raw(" ");
            }

            first = false;
            _writer.Raw(text);
        }

        if (byUid && !items.Any(i => i.Kind == FetchKind.Uid))
        {
            Part("UID " + message.Uid.ToString(CultureInfo.InvariantCulture));
        }

        if (addFlags)
        {
            Part("FLAGS " + ImapSyntax.FormatFlags(message.Flags));
        }

        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case FetchKind.Flags:
                    Part("FLAGS " + ImapSyntax.FormatFlags(message.Flags));
                    break;
                case FetchKind.Uid:
                    Part("UID " + message.Uid.ToString(CultureInfo.InvariantCulture));
                    break;
                case FetchKind.Size:
                    Part("RFC822.SIZE " + message.Size.ToString(CultureInfo.InvariantCulture));
                    break;
                case FetchKind.InternalDate:
                    Part("INTERNALDATE " + ImapSyntax.FormatInternalDate(message.InternalDate));
                    break;
                case FetchKind.Envelope:
                    Part("ENVELOPE " + ImapStructureFormat.Envelope(Structure().Envelope));
                    break;
                case FetchKind.Structure:
                    Part(item.Name + " " + ImapStructureFormat.Structure(Structure().Body, item.Name == "BODYSTRUCTURE"));
                    break;
                default:
                    if (raw is null)
                    {
                        Part(item.Name + " NIL");
                        break;
                    }

                    var bytes = item.Numbered || item.Section == SectionKind.Mime ? SlicePart(raw, item, PartMap()) : Slice(raw, item);
                    if (bytes is null)
                    {
                        // A part that does not exist (or a section that cannot apply to it): NIL, never an error.
                        Part(item.Name + " NIL");
                        break;
                    }

                    Part($"{item.Name} {{{bytes.Length}}}\r\n");
                    await _writer.WriteBytesAsync(bytes, ct).ConfigureAwait(false);
                    break;
            }
        }

        _writer.Line(")");
    }

    /// <summary>
    /// The envelope and structure of a message, never throwing: a missing body, a reader that returns nothing or fails, or a result
    /// the writer cannot use all become the safe minimal structure (plain US-ASCII text of the message's size and line count).
    /// </summary>
    private ImapMessageStructure ReadStructure(byte[]? raw)
    {
        raw ??= [];
        try
        {
            var reader = _services.StructureReader ?? MinimalImapStructureReader.Instance;
            return reader.Read(raw) ?? ImapStructureFormat.Minimal(raw);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = ex.GetType().Name;
            _services.Logger.SessionError(error);
            return ImapStructureFormat.Minimal(raw);
        }
    }

    /// <summary>The part map of a message, never throwing: null (every numbered part then answers NIL) when there is no reader or it fails.</summary>
    private ImapPartMap? ReadPartMap(byte[]? raw)
    {
        if (raw is null || _services.PartReader is not { } reader)
        {
            return null;
        }

        try
        {
            return reader.Read(raw);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = ex.GetType().Name;
            _services.Logger.SessionError(error);
            return null;
        }
    }

    /// <summary>
    /// A numbered part, or null when it does not exist: an unknown number, MIME with no part number, HEADER or TEXT of a part that is
    /// not message/rfc822, or a range that does not lie inside the message. The bytes are the stored ones, never decoded.
    /// </summary>
    private static byte[]? SlicePart(byte[] raw, FetchItem item, ImapPartMap? map)
    {
        if (map is null || item.PartPath is not { } path
            || !map.Parts.TryGetValue(string.Join('.', path.Select(n => n.ToString(CultureInfo.InvariantCulture))), out var ranges))
        {
            return null;
        }

        var range = item.Section switch
        {
            SectionKind.Full => ranges.Body,
            SectionKind.Mime => ranges.Mime,
            SectionKind.Header or SectionKind.HeaderFields or SectionKind.HeaderFieldsNot => ranges.Header,
            SectionKind.Text => ranges.Text,
            _ => null,
        };
        if (range is not { } r || r.Offset < 0 || r.Length < 0 || r.Offset > raw.Length || r.Length > raw.Length - r.Offset)
        {
            return null;
        }

        ReadOnlySpan<byte> section = raw.AsSpan(r.Offset, r.Length);
        if (item.Section is SectionKind.HeaderFields or SectionKind.HeaderFieldsNot)
        {
            section = ImapMessageParts.SelectFields(section, item.Fields ?? [], item.Section == SectionKind.HeaderFieldsNot);
        }

        return Partial(section, item);
    }

    private static byte[]? Slice(byte[] raw, FetchItem item)
    {
        if (item.Section == SectionKind.Mime)
        {
            // MIME names a part, so it cannot stand alone.
            return null;
        }

        var header = ImapMessageParts.HeaderLength(raw);
        ReadOnlySpan<byte> all = raw;
        var section = item.Section switch
        {
            SectionKind.Full => all,
            SectionKind.Header => all[..header],
            SectionKind.Text => all[header..],
            _ => ImapMessageParts.SelectFields(all[..header], item.Fields ?? [], item.Section == SectionKind.HeaderFieldsNot),
        };

        return Partial(section, item);
    }

    /// <summary>The bytes of a section, cut to the partial range of the item when it has one. A range past the end is an empty literal.</summary>
    private static byte[] Partial(ReadOnlySpan<byte> section, FetchItem item)
    {
        if (item.PartialStart is not { } start)
        {
            return section.ToArray();
        }

        if (start >= section.Length)
        {
            return [];
        }

        var length = (int)Math.Min(item.PartialLength ?? long.MaxValue, section.Length - start);
        return section.Slice((int)start, length).ToArray();
    }

    // ---- STORE ----

    private async Task StoreAsync(Request request, string args, bool byUid, CancellationToken ct)
    {
        if (!await NeedSelectedAsync(request, ct).ConfigureAwait(false))
        {
            return;
        }

        var tokens = new ImapTokenizer(args);
        if (!tokens.TryReadWord(out var setText, 1024) || !ImapSequenceSet.TryParse(setText, out var set)
            || !tokens.TryReadWord(out var item, 32))
        {
            await FailAsync(request.Tag, "BAD", null, "STORE needs a message set, an item and flags", ct).ConfigureAwait(false);
            return;
        }

        var upper = item.ToUpperInvariant();
        var silent = upper.EndsWith(".SILENT", StringComparison.Ordinal);
        if (silent)
        {
            upper = upper[..^".SILENT".Length];
        }

        var mode = upper switch { "FLAGS" => 0, "+FLAGS" => 1, "-FLAGS" => 2, _ => -1 };
        var flagText = tokens.ReadRest();
        if (flagText.StartsWith('(') && flagText.EndsWith(')'))
        {
            flagText = flagText[1..^1];
        }

        if (mode < 0 || !TryParseFlags(flagText, out var flags, out var unsupported))
        {
            await FailAsync(request.Tag, "BAD", null, "Invalid STORE item or flags", ct).ConfigureAwait(false);
            return;
        }

        if (unsupported)
        {
            await FailAsync(request.Tag, "NO", "CANNOT", "Only the system flags \\Seen, \\Answered, \\Flagged, \\Deleted and \\Draft can be stored", ct).ConfigureAwait(false);
            return;
        }

        if (_readOnly)
        {
            await FailAsync(request.Tag, "NO", "READ-ONLY", "The folder is read-only", ct).ConfigureAwait(false);
            return;
        }

        var matches = Resolve(set, byUid, _options.MaxFetchMessages);
        if (matches is null)
        {
            await FailAsync(request.Tag, "NO", "LIMIT", "Too many messages in one command; ask for fewer", ct).ConfigureAwait(false);
            return;
        }

        var add = mode == 2 ? MailMarks.None : flags;
        var remove = mode switch { 0 => MailMarks.All & ~flags, 2 => flags, _ => MailMarks.None };
        foreach (var index in matches)
        {
            var current = _view[index];
            var updated = await _services.ReadStore.UpdateFlagsAsync(_mailbox!.Id, _selected!.Value, current.Uid, add, remove, ct).ConfigureAwait(false);
            if (updated is not { } now)
            {
                continue;
            }

            _view[index] = current with { Flags = now };
            if (!silent)
            {
                _writer.Line($"* {index + 1} FETCH ({(byUid ? "UID " + current.Uid.ToString(CultureInfo.InvariantCulture) + " " : string.Empty)}FLAGS {ImapSyntax.FormatFlags(now)})");
                await _writer.FlushIfLargeAsync(ct).ConfigureAwait(false);
            }
        }

        await OkAsync(request.Tag, byUid ? "UID STORE completed" : "STORE completed", ct).ConfigureAwait(false);
    }

    /// <summary>Parses a flag list. <paramref name="unsupported"/> is true for a keyword or <c>\Recent</c>; false return is a syntax error.</summary>
    private static bool TryParseFlags(string text, out MailMarks flags, out bool unsupported)
    {
        flags = MailMarks.None;
        unsupported = false;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 16)
        {
            return false;
        }

        foreach (var word in words)
        {
            if (word.Length > 32)
            {
                return false;
            }

            switch (word.ToUpperInvariant())
            {
                case "\\SEEN": flags |= MailMarks.Seen; break;
                case "\\ANSWERED": flags |= MailMarks.Answered; break;
                case "\\FLAGGED": flags |= MailMarks.Flagged; break;
                case "\\DELETED": flags |= MailMarks.Deleted; break;
                case "\\DRAFT": flags |= MailMarks.Draft; break;
                default:
                    foreach (var c in word)
                    {
                        if (c <= ' ' || c >= 0x7f || c is '(' or ')' or '{' or '"' or '%' or '*' or ']')
                        {
                            return false;
                        }
                    }

                    unsupported = true;
                    break;
            }
        }

        return true;
    }

    // ---- SEARCH ----

    private async Task SearchAsync(Request request, string args, bool byUid, CancellationToken ct)
    {
        if (!await NeedSelectedAsync(request, ct).ConfigureAwait(false))
        {
            return;
        }

        var error = ImapSearchParser.TryParse(args, out var keys);
        if (error != ImapParseError.None)
        {
            await FailAsync(request.Tag, error == ImapParseError.Syntax ? "BAD" : "NO", error == ImapParseError.Syntax ? null : "CANNOT",
                error == ImapParseError.Syntax ? "Invalid SEARCH keys" : "That SEARCH key is not supported", ct).ConfigureAwait(false);
            return;
        }

        var starSeq = _view.Count;
        var starUid = _view.Count > 0 ? _view[^1].Uid : 0;
        var candidates = new List<int>();
        for (var i = 0; i < _view.Count; i++)
        {
            var m = _view[i];
            if (keys.All(k => Matches(k, i + 1, m, starSeq, starUid)))
            {
                candidates.Add(i);
            }
        }

        var subjects = keys.Where(k => k.Kind == SearchKind.Subject).Select(k => k.Text!).ToList();
        if (subjects.Count > 0)
        {
            if (candidates.Count > BuiltInMailFloors.ImapMaxHeaderScan)
            {
                await FailAsync(request.Tag, "NO", "LIMIT", "SUBJECT search needs a narrower search first (FROM, SINCE, ...)", ct).ConfigureAwait(false);
                return;
            }

            var hits = new List<int>();
            foreach (var index in candidates)
            {
                var raw = await _services.ReadStore.ReadAsync(_mailbox!.Id, _selected!.Value, _view[index].Uid, ct).ConfigureAwait(false);
                if (raw is null)
                {
                    continue;
                }

                var subject = ImapMessageParts.FieldValue(raw.AsSpan(0, ImapMessageParts.HeaderLength(raw)), "Subject") ?? string.Empty;
                if (subjects.All(s => subject.Contains(s, StringComparison.OrdinalIgnoreCase)))
                {
                    hits.Add(index);
                }
            }

            candidates = hits;
        }

        var line = new StringBuilder("* SEARCH");
        foreach (var index in candidates)
        {
            line.Append(' ').Append(byUid ? _view[index].Uid : index + 1);
        }

        _writer.Line(line.ToString());
        await OkAsync(request.Tag, byUid ? "UID SEARCH completed" : "SEARCH completed", ct).ConfigureAwait(false);
    }

    private static bool Matches(SearchKey key, int seq, MailMessageSummary m, long starSeq, long starUid) => key.Kind switch
    {
        SearchKind.All => true,
        SearchKind.Seen => (m.Flags & MailMarks.Seen) != 0,
        SearchKind.Unseen => (m.Flags & MailMarks.Seen) == 0,
        SearchKind.Answered => (m.Flags & MailMarks.Answered) != 0,
        SearchKind.Unanswered => (m.Flags & MailMarks.Answered) == 0,
        SearchKind.Flagged => (m.Flags & MailMarks.Flagged) != 0,
        SearchKind.Unflagged => (m.Flags & MailMarks.Flagged) == 0,
        SearchKind.Deleted => (m.Flags & MailMarks.Deleted) != 0,
        SearchKind.Undeleted => (m.Flags & MailMarks.Deleted) == 0,
        SearchKind.Draft => (m.Flags & MailMarks.Draft) != 0,
        SearchKind.Undraft => (m.Flags & MailMarks.Draft) == 0,
        SearchKind.From => m.From is { } from && from.Contains(key.Text!, StringComparison.OrdinalIgnoreCase),
        SearchKind.Since => DateOnly.FromDateTime(m.InternalDate.UtcDateTime) >= key.Date,
        SearchKind.Before => DateOnly.FromDateTime(m.InternalDate.UtcDateTime) < key.Date,
        SearchKind.Uid => key.Set!.Contains(m.Uid, starUid),
        SearchKind.SequenceSet => key.Set!.Contains(seq, starSeq),
        SearchKind.Larger => m.Size > key.Number,
        SearchKind.Smaller => m.Size < key.Number,
        _ => true, // SUBJECT is decided after the cheap keys.
    };

    // ---- IDLE ----

    private async Task IdleAsync(Request request, CancellationToken ct)
    {
        if (await NeedAuthenticatedAsync(request, ct).ConfigureAwait(false) is null)
        {
            return;
        }

        _writer.Line("+ idling");
        await _writer.FlushAsync(ct).ConfigureAwait(false);

        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var deadline = DateTimeOffset.UtcNow + _options.IdleMax;
        // The read waits a little past the IDLE limit so the limit below, not the read, ends a quiet IDLE.
        var read = _reader.ReadLineAsync(_options.IdleMax + TimeSpan.FromSeconds(1), readCts.Token);
        try
        {
            while (true)
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    _writer.Line("* BYE IDLE time limit reached");
                    _closing = true;
                    await _writer.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }

                var wait = remaining < _options.IdlePoll ? remaining : _options.IdlePoll;
                var finished = await Task.WhenAny(read, Task.Delay(wait, ct)).ConfigureAwait(false);
                if (finished != read)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await RefreshAsync(ct).ConfigureAwait(false);
                        await _writer.FlushAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or IOException or TimeoutException or ObjectDisposedException or AuthenticationException))
                    {
                        var error = ex.GetType().Name;
                        _services.Logger.ImapCommandFailed(error);
                    }

                    continue;
                }

                var line = await read.ConfigureAwait(false);
                if (line is null)
                {
                    _closing = true;
                    return;
                }

                if (line.Trim().Equals("DONE", StringComparison.OrdinalIgnoreCase))
                {
                    await OkAsync(request.Tag, "IDLE terminated", ct).ConfigureAwait(false);
                }
                else
                {
                    await FailAsync(request.Tag, "BAD", null, "Expected DONE", ct).ConfigureAwait(false);
                }

                return;
            }
        }
        finally
        {
            if (!read.IsCompleted)
            {
                await readCts.CancelAsync().ConfigureAwait(false);
            }

            try
            {
                await read.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or TimeoutException or ObjectDisposedException)
            {
                // The read was abandoned.
            }
        }
    }
}
