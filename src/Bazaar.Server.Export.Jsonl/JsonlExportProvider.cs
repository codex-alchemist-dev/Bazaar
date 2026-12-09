using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Server.ExportFramework;

namespace Bazaar.Server.Export.Jsonl;

/// <summary>
/// The JSON Lines export provider <c>jsonl.v1</c> (doc 76 section 5.2, doc 44 section 4): records as UTF-8 JSON, one object per line,
/// LF endings, in the order the source gave. Evidence, not a round trip. Output is streamed: a part is cut at <c>part_bytes</c> (default
/// 1 GiB, doc 44 section 4.1) and a row is never split across parts. A closing <c>manifest.json</c> records the schema version, the
/// parts and the row counts; the SHA-256 of each file is added by the registry, not here.
/// </summary>
public sealed partial class JsonlExportProvider : IExportProvider, IExportProviderSelfTest
{
    /// <summary>The provider id.</summary>
    public const string ProviderId = "jsonl.v1";

    /// <summary>The default part size, 1 GiB (doc 44 section 4.1).</summary>
    public const long DefaultPartBytes = 1L << 30;

    /// <summary>The dataset used when the request names none.</summary>
    public const string DefaultDataset = "records";

    private const string _manifestPath = "manifest.json";
    private const string _jsonlMedia = "application/x-ndjson";

    public string Id => ProviderId;

    public string FormatVersion => "1.0.0";

    public bool SupportsRoundTrip => false;

    public ExportScopeKinds SupportedScopes => ExportScopeKinds.All;

    /// <inheritdoc />
    public async IAsyncEnumerable<ExportChunk> GenerateAsync(ExportContext ctx, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var parameters = ctx.Request.Parameters;
        var dataset = parameters.TryGetValue("dataset", out var name) ? name : DefaultDataset;
        if (!DatasetName().IsMatch(dataset))
        {
            throw new ArgumentException("dataset must be 1 to 64 characters of a-z, 0-9, '_', '.' or '-'.", nameof(ctx));
        }

        var partBytes = DefaultPartBytes;
        if (parameters.TryGetValue("part_bytes", out var raw))
        {
            if (!long.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out partBytes) || partBytes < 1)
            {
                throw new ArgumentException("part_bytes must be a positive whole number.", nameof(ctx));
            }
        }

        var parts = new List<(string Path, long Rows, long Bytes)>();
        var buffer = new ArrayBufferWriter<byte>(1024);
        long rowsInPart = 0;
        long bytesInPart = 0;
        long totalRows = 0;
        var partPath = PartPath(dataset, 1);

        await foreach (var row in ctx.Data.ReadAsync(dataset, ctx.Request.Scope, ct).ConfigureAwait(false))
        {
            buffer.Clear();
            WriteRow(buffer, row);
            if (rowsInPart > 0 && bytesInPart + buffer.WrittenCount > partBytes)
            {
                parts.Add((partPath, rowsInPart, bytesInPart));
                partPath = PartPath(dataset, parts.Count + 1);
                rowsInPart = 0;
                bytesInPart = 0;
            }

            yield return new ExportChunk(partPath, _jsonlMedia, buffer.WrittenMemory.ToArray());
            rowsInPart++;
            bytesInPart += buffer.WrittenCount;
            totalRows++;
        }

        if (rowsInPart > 0 || parts.Count == 0)
        {
            if (rowsInPart == 0)
            {
                // An empty dataset still has one (empty) data file, so a reader finds what the manifest names.
                yield return new ExportChunk(partPath, _jsonlMedia, ReadOnlyMemory<byte>.Empty);
            }

            parts.Add((partPath, rowsInPart, bytesInPart));
        }

        yield return new ExportChunk(_manifestPath, "application/json", Manifest(ctx, dataset, totalRows, parts));
    }

    /// <inheritdoc />
    public async ValueTask<string?> SelfTestAsync(CancellationToken ct)
    {
        var fixture = new FixtureSource([
            ExportRow.Of(("id", "1"), ("title", "first"), ("note", null)),
            ExportRow.Of(("id", "2"), ("title", "quo\"te\nline"), ("note", "ünï")),
        ]);
        var request = new ExportRequest(ProviderId, Cdax.Core.Principal.System("self-test"), ExportScope.Instance, new Dictionary<string, string>(), false);
        var ctx = new ExportContext("self-test", request, fixture, null);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await foreach (var chunk in GenerateAsync(ctx, ct).ConfigureAwait(false))
        {
            if (chunk.Path == PartPath(DefaultDataset, 1))
            {
                hash.AppendData(chunk.Data.Span);
            }
        }

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(
            "{\"id\":\"1\",\"title\":\"first\",\"note\":null}\n{\"id\":\"2\",\"title\":\"quo\\u0022te\\nline\",\"note\":\"\\u00FCn\\u00EF\"}\n"));
        return hash.GetHashAndReset().AsSpan().SequenceEqual(expected) ? null : "the fixture output does not match its hash";
    }

    private static string PartPath(string dataset, int part) => part == 1 ? $"{dataset}.jsonl" : $"{dataset}.{part:D4}.jsonl";

    private static void WriteRow(ArrayBufferWriter<byte> buffer, ExportRow row)
    {
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (field, value) in row.Fields)
            {
                writer.WriteString(field, value);
            }

            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);
    }

    private static byte[] Manifest(ExportContext ctx, string dataset, long rows, List<(string Path, long Rows, long Bytes)> parts)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", ProviderId);
            writer.WriteString("schema_version", "1.0.0");
            writer.WriteString("run_id", ctx.RunId);
            writer.WriteString("dataset", dataset);
            writer.WriteString("scope_kind", ctx.Request.Scope.Kind);
            if (ctx.Request.Scope.ScopeId is { } scopeId)
            {
                writer.WriteString("scope_id", scopeId);
            }

            writer.WriteNumber("rows", rows);
            writer.WriteStartArray("parts");
            foreach (var (path, partRows, bytes) in parts)
            {
                writer.WriteStartObject();
                writer.WriteString("path", path);
                writer.WriteNumber("rows", partRows);
                writer.WriteNumber("bytes", bytes);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    [GeneratedRegex("^[a-z0-9_.-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatasetName();

    private sealed class FixtureSource(IReadOnlyList<ExportRow> rows) : IExportDataSource
    {
        public async IAsyncEnumerable<ExportRow> ReadAsync(string dataset, ExportScope scope, [EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var row in rows)
            {
                yield return row;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
