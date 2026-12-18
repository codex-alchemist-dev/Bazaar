using System.Globalization;
using Bazaar.Vms.Sockets;

namespace Bazaar.Guest.Agent;

/// <summary>Settings for one agent run. Production builds them from the command line; tests build them directly.</summary>
public sealed record GuestAgentOptions
{
    /// <summary>Default program for a terminal: the POSIX shell on Linux.</summary>
    public static string DefaultShell => OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";

    /// <summary>VM id the host provisioned this guest for. Echoed in Hello.</summary>
    public required string VmId { get; init; }

    /// <summary>Fixed per-VM value the host chose at provisioning. Echoed in Hello so the host can check it reached the guest it prepared. It never changes, so it gives no replay protection.</summary>
    public required string Nonce { get; init; }

    /// <summary>Directories file transfers may use. Absolute paths.</summary>
    public required IReadOnlyList<string> AllowedRoots { get; init; }

    /// <summary>Program that PtyOpen starts.</summary>
    public string ShellPath { get; init; } = DefaultShell;

    /// <summary>Execs allowed to run at once. An Exec over the cap is refused.</summary>
    public int MaxConcurrentExecs { get; init; } = 4;

    /// <summary>Gap between the heartbeats the agent sends on its own.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Byte channel to the host. Stdio unless the boot unit says otherwise.</summary>
    public GuestTransportKind Transport { get; init; } = GuestTransportKind.Stdio;

    /// <summary>Hyper-V service GUID to dial for <see cref="GuestTransportKind.HvSocket"/>. The default matches the host listener's default.</summary>
    public Guid HvSocketServiceId { get; init; } = HvSocketAddress.DefaultServiceId;

    /// <summary>Port to dial for <see cref="GuestTransportKind.Vsock"/>. The default matches the host listener's default.</summary>
    public uint VsockPort { get; init; } = HvSocketAddress.DefaultPort;

    /// <summary>CID to dial for <see cref="GuestTransportKind.Vsock"/>. 2 is the host.</summary>
    public uint VsockHostCid { get; init; } = 2;

    /// <summary>How long a socket transport keeps retrying to reach the host before the agent gives up.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Unix socket the in-VM <c>bazaar</c> command talks to (doc 17 "In-VM bazaar command"), or null for none. The agent creates it with mode
    /// 0600 inside a directory it makes 0700, so only the agent's own user can connect. Set by <c>--tools-socket</c>.
    /// </summary>
    public string? ToolsSocketPath { get; init; }

    /// <summary>
    /// Named pipe the in-VM <c>bazaar</c> command talks to on a Windows guest, or null for none. Its ACL lets only the agent's own user
    /// connect and refuses network logons. Set by <c>--tools-pipe</c> (a plain name, letters, digits, <c>.</c>, <c>_</c>, <c>-</c>).
    /// </summary>
    public string? ToolsPipeName { get; init; }

    /// <summary>Agent build string sent in Hello.</summary>
    public string AgentVersion { get; init; } = typeof(GuestAgentOptions).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>How long startup waits for <c>--nonce-file</c> to appear with content. Zero reads the file at once. Set by <c>--nonce-wait-seconds</c>.</summary>
    internal TimeSpan NonceWait { get; init; }

    /// <summary>The nonce file a deferred parse has not read yet. Null once the nonce is resolved, and always null from <see cref="Parse(IReadOnlyList{string})"/>.</summary>
    internal string? PendingNonceFile { get; init; }

    /// <summary>Environment variable that can carry the Hello nonce. It is removed from the process environment once read.</summary>
    public const string NonceEnvironmentVariable = "BAZAAR_GUEST_NONCE";

    /// <summary>Largest value <c>--nonce-wait-seconds</c> accepts.</summary>
    public const int MaxNonceWaitSeconds = 3600;

    /// <summary>Gap between the looks at the nonce file while <c>--nonce-wait-seconds</c> is in force.</summary>
    private static readonly TimeSpan _noncePollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Parses the command line. Options: <c>--vm-id</c> (required), the Hello nonce from exactly one of <c>--nonce-file</c>, the
    /// <c>BAZAAR_GUEST_NONCE</c> environment variable or <c>--nonce</c> (see the remarks), <c>--nonce-wait-seconds</c> (1 to 3600; absent means the
    /// nonce file must exist now; needs <c>--nonce-file</c>, see the remarks), <c>--root</c> (repeatable,
    /// absolute, at least one), <c>--shell</c>, <c>--max-execs</c>, <c>--heartbeat-seconds</c>, <c>--transport</c>
    /// (<c>stdio</c>, <c>hvsock</c> or <c>vsock</c>; default <c>stdio</c>), <c>--hvsock-service-id</c>, <c>--vsock-port</c>, <c>--vsock-cid</c>,
    /// <c>--connect-timeout-seconds</c>, <c>--tools-socket</c> (absolute path of the in-VM command socket) or <c>--tools-pipe</c> (its named pipe on Windows); with neither there
    /// is no in-VM command.
    /// </summary>
    /// <remarks>
    /// VM id and nonce come from the command line, not from the image. The golden image is shared by every VM of a
    /// kind, so the boot unit that starts the agent passes the per-VM values the host chose at provisioning.
    /// <para>
    /// <b><c>--nonce</c> is visible to every other process in the guest</b> (<c>/proc/&lt;pid&gt;/cmdline</c> is world-readable on Linux, and process
    /// listings show it on Windows). Prefer <c>--nonce-file &lt;path&gt;</c>: the file is read, one trailing newline is trimmed, it must not be empty, and
    /// the agent then tries to delete it (a file that cannot be deleted is only logged). Next best is <c>BAZAAR_GUEST_NONCE</c>, which is removed from
    /// the agent's environment once read so no child inherits it. Precedence of what is accepted is file, then environment, then <c>--nonce</c>, but
    /// only one source may be given. <c>--nonce</c> stays for tests and for stdio and Windows Sandbox runs where the guest is not shared.
    /// </para>
    /// <para>
    /// <c>--nonce-wait-seconds &lt;n&gt;</c> lets the agent start before the host has written the nonce file: the host delivers the nonce into the running
    /// guest after the VM has started. With it, the agent looks at the file every 250 ms until the file exists and holds a non-empty nonce (a file that is
    /// still empty is the host mid-write, so it is retried), or <c>n</c> seconds have passed, and then fails. The file is read, trimmed and deleted as
    /// above. Waiting is async, so a caller that uses it calls <see cref="ParseAsync(IReadOnlyList{string}, CancellationToken)"/>; the synchronous
    /// <see cref="Parse(IReadOnlyList{string})"/> refuses it.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">An option is unknown or lacks its value, a required option is missing, the nonce is given twice, or <c>--nonce-wait-seconds</c> is out of range, lacks <c>--nonce-file</c>, or is used with the synchronous parse.</exception>
    public static GuestAgentOptions Parse(IReadOnlyList<string> args)
    {
        var options = Parse(args, null, null);
        return options.PendingNonceFile is null
            ? options
            : throw new ArgumentException("--nonce-wait-seconds needs GuestAgentOptions.ParseAsync, which waits for the nonce file.");
    }

    /// <summary>
    /// Parses the command line like <see cref="Parse(IReadOnlyList{string})"/>, then resolves the nonce, waiting for <c>--nonce-file</c> when
    /// <c>--nonce-wait-seconds</c> is given (see the remarks there).
    /// </summary>
    /// <exception cref="ArgumentException">As for <see cref="Parse(IReadOnlyList{string})"/>, or the nonce file did not get a nonce in time. The message never carries the nonce.</exception>
    public static async Task<GuestAgentOptions> ParseAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var options = Parse(args, null, null);
        return await options.ResolveNonceAsync(null, null, ct).ConfigureAwait(false);
    }

    /// <summary>Parses the command line with the nonce environment variable and the log made explicit, so tests do not touch the process environment.</summary>
    /// <remarks>The result may still have <see cref="PendingNonceFile"/> set; <see cref="ResolveNonceAsync"/> finishes it.</remarks>
    internal static GuestAgentOptions Parse(IReadOnlyList<string> args, INonceEnvironment? environment, TextWriter? log)
    {
        ArgumentNullException.ThrowIfNull(args);
        environment ??= ProcessNonceEnvironment.Instance;
        log ??= Console.Error;
        string? nonceFile = null;
        int? nonceWaitSeconds = null;

        string? vmId = null;
        string? nonce = null;
        string? shell = null;
        var roots = new List<string>();
        var maxExecs = 4;
        var heartbeatSeconds = 30;
        var transport = GuestTransportKind.Stdio;
        var serviceId = HvSocketAddress.DefaultServiceId;
        var vsockPort = HvSocketAddress.DefaultPort;
        uint vsockCid = 2;
        var connectSeconds = 60;
        string? toolsSocket = null;
        string? toolsPipe = null;

        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (i + 1 >= args.Count)
            {
                throw new ArgumentException($"Option '{name}' needs a value.");
            }

            var value = args[++i];
            switch (name)
            {
                case "--vm-id":
                    vmId = value;
                    break;
                case "--nonce":
                    nonce = value;
                    break;
                case "--nonce-file":
                    nonceFile = value;
                    break;
                case "--nonce-wait-seconds":
                    nonceWaitSeconds = ParseNonceWait(value);
                    break;
                case "--root":
                    roots.Add(value);
                    break;
                case "--shell":
                    shell = value;
                    break;
                case "--max-execs":
                    maxExecs = ParsePositive(name, value);
                    break;
                case "--heartbeat-seconds":
                    heartbeatSeconds = ParsePositive(name, value, _maxTimerSeconds);
                    break;
                case "--transport":
                    transport = value switch
                    {
                        "stdio" => GuestTransportKind.Stdio,
                        "hvsock" => GuestTransportKind.HvSocket,
                        "vsock" => GuestTransportKind.Vsock,
                        _ => throw new ArgumentException("--transport must be stdio, hvsock or vsock."),
                    };
                    break;
                case "--hvsock-service-id":
                    serviceId = Guid.TryParse(value, out var parsed) && parsed != Guid.Empty
                        ? parsed
                        : throw new ArgumentException("--hvsock-service-id must be a GUID.");
                    break;
                case "--vsock-port":
                    vsockPort = (uint)ParsePositive(name, value);
                    break;
                case "--vsock-cid":
                    vsockCid = (uint)ParsePositive(name, value);
                    break;
                case "--connect-timeout-seconds":
                    connectSeconds = ParsePositive(name, value, _maxTimerSeconds);
                    break;
                case "--tools-socket":
                    toolsSocket = Path.IsPathFullyQualified(value) ? value : throw new ArgumentException("--tools-socket must be an absolute path.");
                    break;
                case "--tools-pipe":
                    toolsPipe = IsPipeName(value) ? value : throw new ArgumentException("--tools-pipe must be a plain pipe name (letters, digits, '.', '_', '-').");
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{name}'.");
            }
        }

        if (string.IsNullOrEmpty(vmId))
        {
            throw new ArgumentException("--vm-id is required.");
        }

        // ResolveNonce runs first so the environment variable is cleared even when this option is refused.
        var nonceWait = TimeSpan.FromSeconds(nonceWaitSeconds ?? 0);
        nonce = ResolveNonce(nonce, nonceFile, deferFile: nonceWait > TimeSpan.Zero, environment, log);
        if (nonceWaitSeconds is not null && nonceFile is null)
        {
            throw new ArgumentException("--nonce-wait-seconds needs --nonce-file: only the nonce file can be waited for.");
        }

        if (toolsSocket is not null && toolsPipe is not null)
        {
            throw new ArgumentException("Give --tools-socket or --tools-pipe, not both.");
        }

        if (roots.Count == 0)
        {
            throw new ArgumentException("At least one --root is required.");
        }

        foreach (var root in roots)
        {
            if (!Path.IsPathFullyQualified(root))
            {
                throw new ArgumentException($"--root '{root}' must be an absolute path.");
            }
        }

        return new GuestAgentOptions
        {
            VmId = vmId,
            Nonce = nonce ?? string.Empty,
            PendingNonceFile = nonce is null ? nonceFile : null,
            NonceWait = nonceWait,
            AllowedRoots = roots.Select(root => Path.GetFullPath(root)).ToArray(),
            ShellPath = shell ?? DefaultShell,
            MaxConcurrentExecs = maxExecs,
            HeartbeatInterval = TimeSpan.FromSeconds(heartbeatSeconds),
            Transport = transport,
            HvSocketServiceId = serviceId,
            VsockPort = vsockPort,
            VsockHostCid = vsockCid,
            ConnectTimeout = TimeSpan.FromSeconds(connectSeconds),
            ToolsSocketPath = toolsSocket,
            ToolsPipeName = toolsPipe,
        };
    }

    /// <summary>
    /// Finishes a parse that deferred the nonce file. Looks at the file every 250 ms until it holds a non-empty nonce, or <see cref="NonceWait"/>
    /// has passed by the clock, then fails. Returns this when nothing was deferred. The clock and the delay are injectable so tests do not sleep.
    /// </summary>
    internal async Task<GuestAgentOptions> ResolveNonceAsync(TimeProvider? clock, TextWriter? log, CancellationToken ct)
    {
        if (PendingNonceFile is null)
        {
            return this;
        }

        clock ??= TimeProvider.System;
        log ??= Console.Error;
        var path = PendingNonceFile;
        var deadline = clock.GetUtcNow() + NonceWait;
        while (true)
        {
            var nonce = TryReadPendingNonce(path, log);
            if (nonce is not null)
            {
                return this with { Nonce = nonce, PendingNonceFile = null };
            }

            if (clock.GetUtcNow() >= deadline)
            {
                throw new ArgumentException($"--nonce-file '{path}' did not get a nonce within {(int)NonceWait.TotalSeconds} seconds.");
            }

            await Task.Delay(_noncePollInterval, clock, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Picks the one nonce source. The environment variable is removed whenever it is present, even when another source was also given (which is then
    /// an error), so a refused start does not leave the nonce in the environment. Returns null when the file is deferred and not read yet.
    /// </summary>
    private static string? ResolveNonce(string? argument, string? file, bool deferFile, INonceEnvironment environment, TextWriter log)
    {
        var fromEnvironment = environment.Take(NonceEnvironmentVariable);
        if (fromEnvironment is { Length: 0 })
        {
            fromEnvironment = null;
        }

        var given = (argument is not null ? 1 : 0) + (file is not null ? 1 : 0) + (fromEnvironment is not null ? 1 : 0);
        if (given > 1)
        {
            throw new ArgumentException("Give the nonce through exactly one of --nonce-file, BAZAAR_GUEST_NONCE or --nonce.");
        }

        if (file is not null && deferFile)
        {
            return null;
        }

        string? nonce;
        if (file is not null)
        {
            nonce = ReadNonceFile(file, log);
        }
        else
        {
            nonce = fromEnvironment ?? argument;
        }

        return string.IsNullOrEmpty(nonce)
            ? throw new ArgumentException("A nonce is required: --nonce-file, BAZAAR_GUEST_NONCE or --nonce, and it must not be empty.")
            : nonce;
    }

    private static string ReadNonceFile(string path, TextWriter log)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ArgumentException($"--nonce-file '{path}' could not be read: {ex.Message}");
        }

        text = TrimOneTrailingNewline(text);
        DeleteNonceFile(path, log);
        return text;
    }

    /// <summary>
    /// One look at a deferred nonce file. Returns the nonce once the file exists and holds one after its trailing newline is trimmed, and deletes it.
    /// Returns null while the file is absent, cannot be read yet, or is still empty (the host is mid-write). Never reports the content.
    /// </summary>
    private static string? TryReadPendingNonce(string path, TextWriter log)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        text = TrimOneTrailingNewline(text);
        if (text.Length == 0)
        {
            return null;
        }

        DeleteNonceFile(path, log);
        return text;
    }

    private static string TrimOneTrailingNewline(string text)
    {
        if (text.EndsWith("\r\n", StringComparison.Ordinal))
        {
            return text[..^2];
        }

        return text.EndsWith('\n') ? text[..^1] : text;
    }

    private static void DeleteNonceFile(string path, TextWriter log)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.WriteLine($"bazaar-guest-agent: could not delete the nonce file '{path}': {ex.Message}");
        }
    }

    private static int ParseNonceWait(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= MaxNonceWaitSeconds
            ? number
            : throw new ArgumentException($"--nonce-wait-seconds must be a whole number from 1 to {MaxNonceWaitSeconds}.");

    /// <summary>The most seconds a timer accepts (its due time is at most 4,294,967,294 ms); longer values are refused at the command line.</summary>
    private const int _maxTimerSeconds = 4_294_967;

    private static int ParsePositive(string name, string value, int max = int.MaxValue) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= max
            ? number
            : throw new ArgumentException(max == int.MaxValue
                ? $"{name} must be a positive whole number."
                : $"{name} must be a positive whole number of at most {max}.");

    /// <summary>A pipe name of 1 to 64 letters, digits, <c>.</c>, <c>_</c> or <c>-</c>, not starting with a dot (no path, no <c>\\.\pipe\</c> prefix).</summary>
    internal static bool IsPipeName(string value) =>
        value.Length is > 0 and <= 64 && value[0] != '.' && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
}

/// <summary>Where the agent reads and clears the nonce environment variable. A seam so tests leave the process environment alone.</summary>
internal interface INonceEnvironment
{
    /// <summary>Returns the variable's value and removes it, or null when it is not set.</summary>
    string? Take(string name);
}

internal sealed class ProcessNonceEnvironment : INonceEnvironment
{
    public static ProcessNonceEnvironment Instance { get; } = new();

    public string? Take(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value is not null)
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        return value;
    }
}
