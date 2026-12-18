using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Vms;

namespace Bazaar.Guest.Agent;

/// <summary>
/// The guest half of the in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command"; mechanics PROPOSED). It listens on a Unix socket that
/// only the agent's own user can open, reads one request line per connection, forwards it to the host as a <see cref="ToolCall"/> frame,
/// and writes the host's <see cref="ToolResult"/> back as one line. It holds no token or key: the host knows the caller from the channel.
/// </summary>
/// <remarks>
/// Request line: <c>{"tool":"gc.post","args":{...}}</c> (an empty or missing tool asks for the tool list). Answer line:
/// <c>{"status":"ran|refused|fault","result":{...}}</c>.
/// </remarks>
internal sealed class ToolSocketServer : IAsyncDisposable
{
    /// <summary>Longest request line accepted, in bytes. A frame holds at most 1 MiB, so a larger request could never be sent.</summary>
    internal const int MaxRequestBytes = 512 * 1024;

    private readonly string _path;
    private readonly OutboundQueue _outbound;
    private readonly TextWriter _log;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ToolResult>> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private Socket? _listener;
    private Task _accept = Task.CompletedTask;
    private long _next;

    private ToolSocketServer(string path, OutboundQueue outbound, TextWriter log)
    {
        _path = path;
        _outbound = outbound;
        _log = log;
    }

    /// <summary>
    /// Starts the server, or returns null (and logs why) when the socket cannot be made private: on Windows, or when its directory exists
    /// and other users can enter it.
    /// </summary>
    public static ToolSocketServer? TryStart(string path, OutboundQueue outbound, TextWriter log)
    {
        if (OperatingSystem.IsWindows())
        {
            // shortcut: Unix file modes are the access check; a Windows guest needs an ACL'd named pipe. Add it with the Windows golden image.
            log.WriteLine("The in-VM bazaar command is not offered on Windows guests yet.");
            return null;
        }

        var dir = Path.GetDirectoryName(path)!;
        if (Directory.Exists(dir))
        {
            var mode = File.GetUnixFileMode(dir);
            if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            {
                log.WriteLine($"The in-VM bazaar command is off: '{dir}' is open to other users (it must be 0700).");
                return null;
            }
        }
        else
        {
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.Delete(path);
        var server = new ToolSocketServer(path, outbound, log);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
        }
        catch
        {
            listener.Dispose();
            throw;
        }

        server._listener = listener;
        server._accept = Task.Run(server.AcceptLoopAsync);
        return server;
    }

    /// <summary>Hands a host answer to the command that waits for it. An answer nobody waits for is dropped.</summary>
    public void Complete(ToolResult result)
    {
        if (result.Id is not null && _pending.TryRemove(result.Id, out var waiter))
        {
            waiter.TrySetResult(result);
        }
    }

    /// <summary>Stops listening, removes the socket and fails every waiting command.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener?.Dispose();
        await _accept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        foreach (var waiter in _pending.Values)
        {
            waiter.TrySetCanceled();
        }

        _pending.Clear();
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
            // Removed on the next start anyway.
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener!.AcceptAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(Socket client)
    {
        await using var stream = new NetworkStream(client, ownsSocket: true);
        string answer;
        try
        {
            var line = await ReadLineAsync(stream, _stop.Token);
            answer = line is null || !TryParse(line, out var tool, out var args)
                ? Answer(ToolCallStatus.Refused, """{"error":"bad_request"}""")
                : await ForwardAsync(tool, args);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
            answer = Answer(ToolCallStatus.Fault, """{"error":"channel_closed"}""");
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(answer + "\n");
            await stream.WriteAsync(bytes);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _log.WriteLine($"The bazaar command left before its answer: {ex.Message}");
        }
    }

    private async Task<string> ForwardAsync(string tool, string args)
    {
        var id = "t" + Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var waiter = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            await _outbound.SendAsync(new ToolCall(id, tool, args), _stop.Token);
            var result = await waiter.Task.WaitAsync(_stop.Token);
            return Answer(result.Status, result.ResultJson);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Threading.Channels.ChannelClosedException)
        {
            return Answer(ToolCallStatus.Fault, """{"error":"channel_closed"}""");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>One answer line. A result that is not valid JSON is passed as a string, so the line always parses.</summary>
    internal static string Answer(string status, string resultJson)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("status", status);
            writer.WritePropertyName("result");
            try
            {
                using var doc = JsonDocument.Parse(resultJson);
                doc.RootElement.WriteTo(writer);
            }
            catch (JsonException)
            {
                writer.WriteStringValue(resultJson);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Reads the request: <c>tool</c> a string (may be empty), <c>args</c> an object (default <c>{}</c>).</summary>
    internal static bool TryParse(string line, out string tool, out string args)
    {
        tool = string.Empty;
        args = "{}";
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("tool", out var t))
            {
                if (t.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                tool = t.GetString()!;
            }

            if (root.TryGetProperty("args", out var a))
            {
                if (a.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                args = a.GetRawText();
            }

            return tool.Length <= 128;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads up to the first newline, or the end of the stream; null when the line is longer than <see cref="MaxRequestBytes"/>.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0)
            {
                break;
            }

            var newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            buffer.Write(chunk, 0, newline < 0 ? read : newline);
            if (buffer.Length > MaxRequestBytes)
            {
                return null;
            }

            if (newline >= 0)
            {
                break;
            }
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
