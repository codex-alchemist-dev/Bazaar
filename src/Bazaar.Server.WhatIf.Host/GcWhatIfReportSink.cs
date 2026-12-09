using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// <see cref="IWhatIfReportSink"/> over the GC log writer: the one <c>system</c> entry a finished run leaves in the main GC
/// (docs/design/26 section 3 "GC"). The client message id is a hash of the report, so a retry of the same report adds nothing.
/// </summary>
public sealed class GcWhatIfReportSink(IGcLogWriter writer) : IWhatIfReportSink
{
    /// <summary>The author id of server-generated system entries.</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-000000000001");

    public async Task PostSystemEntryAsync(Guid gcId, string text, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("kind", "what_if_report");
            json.WriteString("text", text);
            json.WriteEndObject();
        }

        await writer.AppendAsync(
            new AppendRequest(gcId, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, "what-if-report:" + hash)
            {
                PayloadJson = Encoding.UTF8.GetString(buffer.WrittenSpan),
            },
            ct).ConfigureAwait(false);
    }
}
