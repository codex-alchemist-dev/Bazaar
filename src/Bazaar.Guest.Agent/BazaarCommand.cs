using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Bazaar.Guest.Agent;

/// <summary>
/// The in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command"): <c>bazaar tools</c> lists the tools the running turn may call from the VM,
/// <c>bazaar &lt;tool&gt; [--json '&lt;args&gt;']</c> calls one. It talks only to the local guest agent's socket and holds no secret. Prints the
/// host's JSON answer on stdout; exit 0 when the tool ran, 2 when it was refused or denied, 1 on a guest or channel fault.
/// </summary>
internal static class BazaarCommand
{
    /// <summary>Socket the golden image's guest agent listens on (its directory is root-only, 0700).</summary>
    public const string DefaultSocketPath = "/run/bazaar/tools.sock";

    /// <summary>Runs the command. <paramref name="args"/> may start with <c>--socket &lt;path&gt;</c>.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        var socket = DefaultSocketPath;
        var rest = args.ToList();
        if (rest.Count >= 2 && rest[0] == "--socket")
        {
            socket = rest[1];
            rest.RemoveRange(0, 2);
        }

        string tool;
        var json = "{}";
        if (rest.Count == 1 && rest[0] == "tools")
        {
            tool = string.Empty;
        }
        else if (rest.Count is 1 or 3 && !rest[0].StartsWith('-') && (rest.Count == 1 || rest[1] == "--json"))
        {
            tool = rest[0];
            if (rest.Count == 3)
            {
                json = rest[2];
            }
        }
        else
        {
            await stderr.WriteLineAsync("usage: bazaar tools | bazaar <tool> [--json '<arguments object>']");
            return 2;
        }

        string request;
        try
        {
            request = Request(tool, json);
        }
        catch (JsonException)
        {
            await stderr.WriteLineAsync("bazaar: --json must be a JSON object.");
            return 2;
        }

        string? line;
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(socket));
            await using var stream = new NetworkStream(client, ownsSocket: false);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"));
            client.Shutdown(SocketShutdown.Send);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            line = await reader.ReadLineAsync();
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            await stderr.WriteLineAsync($"bazaar: the guest agent is not reachable ({ex.Message}).");
            return 1;
        }

        if (line is null)
        {
            await stderr.WriteLineAsync("bazaar: the guest agent closed the connection without an answer.");
            return 1;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var status = doc.RootElement.GetProperty("status").GetString();
            await stdout.WriteLineAsync(doc.RootElement.GetProperty("result").GetRawText());
            return status switch
            {
                "ran" => 0,
                "refused" => 2,
                _ => 1,
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            await stderr.WriteLineAsync("bazaar: the guest agent sent an answer that is not valid.");
            return 1;
        }
    }

    /// <summary>The request line. Throws <see cref="JsonException"/> when <paramref name="json"/> is not a JSON object.</summary>
    internal static string Request(string tool, string json)
    {
        using var args = JsonDocument.Parse(json);
        if (args.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("not an object");
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("tool", tool);
            writer.WritePropertyName("args");
            args.RootElement.WriteTo(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
