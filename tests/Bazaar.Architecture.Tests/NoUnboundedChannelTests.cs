using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// No production queue grows without bound (doc 01 fan-out, doc 02 backpressure, doc 09 Resting, doc 13 Skimmer): a
/// <c>Channel.CreateUnbounded</c> call under <c>src/</c> is refused unless the file is listed below with the reason its depth
/// is bounded some other way. The baseline is empty: every listed file is a justified exception, not debt. A listed file that no
/// longer calls it fails too, so the list only shrinks. Test projects are not scanned.
/// </summary>
public sealed class NoUnboundedChannelTests
{
    private static readonly Regex _call = new(@"\bChannel\s*\.\s*CreateUnbounded\b", RegexOptions.CultureInvariant);

    /// <summary>Repo-relative path (forward slashes) and the reason the queue is bounded by something else.</summary>
    private static readonly Dictionary<string, string> _justified = new(StringComparer.Ordinal)
    {
        ["src/Bazaar.Server.Wire/Connection/WireConnection.cs"] =
            "Bounded by bytes and frames together in TryWrite (wire.outbound_queue_max_kib and wire.outbound_queue_max); past the hard cap the socket closes with 4413.",
        ["src/Bazaar.Server.Wire/Sync/BoundedOutbound.cs"] =
            "Depth counter enforces wire.outbound_queue_max for events; control frames are few and the connection layer caps the whole socket.",
        ["src/Shared/VmSockets/VsockStream.cs"] =
            "Every write is awaited until the pump finishes it, so depth is at most the number of concurrent writers on one stream.",
        ["src/Bazaar.Server.VmTransport/GuestChannel.cs"] =
            "Both queues are byte-counted: exec output stops at the per-exec cap with a truncation marker, terminal output at the pending-bytes cap.",
        ["src/Bazaar.Server.DevSandbox.Wasm/WasmSandboxEngine.cs"] =
            "The guest is cut off after MaxHostCalls host calls, so at most that many calls are ever queued.",
        ["src/Bazaar.RyuseiFuda/Orrery/RyuseiEventListener.cs"] =
            "Holds 8-byte sequence numbers only (the row is re-read on drain); a bounded queue would lose events because task events have no cursor yet.",
        ["src/Bazaar.Client.Abstractions/Wire/WireClient.cs"] =
            "Client side inbound: the server caps what one connection may have queued (4413), and the client drains it on its own loop.",
        ["src/Bazaar.Sdk/BazaarClient.cs"] =
            "Client side inbound events: the server caps what one connection may have queued (4413), and the SDK caller drains the stream.",
        ["src/Bazaar.Client.Terminal/Program.cs"] =
            "Lines the human typed in the local terminal, one per Enter; the sender awaits the wire.",
        ["src/Bazaar.Client.Terminal/Calcinato/CalcinatoHost.cs"] =
            "Key presses read from the local console; a person cannot produce them faster than the loop drains them.",
    };

    [Fact]
    public void No_production_code_creates_an_unbounded_channel_without_a_listed_reason()
    {
        var offenders = Scan().Keys.Where(p => !_justified.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();

        Assert.True(offenders.Count == 0,
            "Channel.CreateUnbounded in production code. Use Channel.CreateBounded with an explicit full mode (coalesce, drop oldest with a counter), "
            + "or list the file in NoUnboundedChannelTests with the reason its depth is bounded:\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void Every_listed_exception_still_calls_it()
    {
        var found = Scan();
        var stale = _justified.Keys.Where(p => !found.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();

        Assert.True(stale.Count == 0, "Listed files that no longer call Channel.CreateUnbounded; delete the entry:\n  " + string.Join("\n  ", stale));
    }

    [Fact]
    public void Every_exception_has_a_reason()
    {
        Assert.All(_justified, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), kv.Key));
    }

    [Fact]
    public void The_scan_sees_the_known_call_sites()
    {
        Assert.NotEmpty(Scan());
    }

    private static Dictionary<string, int> Scan()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoPaths.Root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            var hits = File.ReadLines(file).Count(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && _call.IsMatch(l));
            if (hits > 0)
            {
                result[relative] = hits;
            }
        }

        return result;
    }
}
