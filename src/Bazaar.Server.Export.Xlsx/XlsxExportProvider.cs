using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.ExportFramework;

namespace Bazaar.Server.Export.Xlsx;

/// <summary>
/// The XLSX export provider <c>xlsx.table</c> (doc 76 section 5.2, Resibo <c>excel_general</c>): one flat table as a workbook with a raw
/// <c>Data</c> sheet and a formula-driven <c>Summary</c> sheet. It supports a round trip: with a token it writes the token in a hidden
/// cell on a hidden sheet (section 6.3). Every value is stored as text, so a value that starts with <c>=</c> is never a formula. The
/// token comes from the registry, which signs it with the Identity Service's export key through <see cref="ISnapshotSigner"/>; this
/// provider fails closed: a request for a token without one in the context produces nothing, and the registry already refuses to run
/// when no signer is available.
/// </summary>
public sealed partial class XlsxExportProvider : IExportProvider, IExportProviderSelfTest
{
    /// <summary>The provider id.</summary>
    public const string ProviderId = "xlsx.table";

    /// <summary>The dataset used when the request names none.</summary>
    public const string DefaultDataset = "table";

    /// <summary>The media type of an <c>.xlsx</c> file.</summary>
    public const string MediaType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const int _chunkBytes = 64 * 1024;

    public string Id => ProviderId;

    public string FormatVersion => "1.0.0";

    public bool SupportsRoundTrip => true;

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

        if (ctx.Request.IncludeRoundTripToken && string.IsNullOrEmpty(ctx.RoundTripToken))
        {
            // Fail closed (doc 76 section 6.3): a round-trip file without its signed token could be re-imported as "overwrite with ours".
            throw new InvalidOperationException("A round-trip export needs a signed token and none was supplied.");
        }

        string[]? header = parameters.TryGetValue("columns", out var columns) && columns.Length > 0
            ? [.. columns.Split(',', StringSplitOptions.TrimEntries)]
            : null;
        var rows = new List<string?[]>();
        var rowNumber = 0;
        await foreach (var row in ctx.Data.ReadAsync(dataset, ctx.Request.Scope, ct).ConfigureAwait(false))
        {
            rowNumber++;
            header ??= [.. row.Fields.Select(f => f.Key)];
            rows.Add(Values(row, header, rowNumber));
        }

        header ??= [];
        CheckHeader(header);
        var bytes = XlsxWorkbookWriter.Write(header, rows, ctx.Request.IncludeRoundTripToken ? ctx.RoundTripToken : null);
        var path = dataset + ".xlsx";
        for (var offset = 0; offset < bytes.Length; offset += _chunkBytes)
        {
            ct.ThrowIfCancellationRequested();
            yield return new ExportChunk(path, MediaType, bytes.AsMemory(offset, Math.Min(_chunkBytes, bytes.Length - offset)));
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> SelfTestAsync(CancellationToken ct)
    {
        var fixture = new FixtureSource([
            ExportRow.Of(("id", "1"), ("title", "a,b"), ("note", null)),
            ExportRow.Of(("id", "2"), ("title", "=1+1\nthere"), ("note", "ünï")),
        ]);
        var request = new ExportRequest(ProviderId, Cdax.Core.Principal.System("self-test"), ExportScope.Instance, new Dictionary<string, string>(), true);
        var ctx = new ExportContext("self-test", request, fixture, "v1.fixture.fixture");
        using var file = new MemoryStream();
        await foreach (var chunk in GenerateAsync(ctx, ct).ConfigureAwait(false))
        {
            file.Write(chunk.Data.Span);
        }

        file.Position = 0;
        var table = XlsxTableReader.Read(file);
        var expected = new[] { new[] { "1", "a,b", null }, ["2", "=1+1\nthere", "ünï"] };
        var ok = table.Token == "v1.fixture.fixture"
            && table.Header.SequenceEqual(["id", "title", "note"])
            && table.Rows.Count == 2
            && table.Rows.Zip(expected).All(p => p.First.SequenceEqual(p.Second));
        if (!ok)
        {
            return "the fixture workbook did not read back as written";
        }

        var again = new MemoryStream();
        await foreach (var chunk in GenerateAsync(ctx, ct).ConfigureAwait(false))
        {
            again.Write(chunk.Data.Span);
        }

        return SHA256.HashData(file.ToArray()).AsSpan().SequenceEqual(SHA256.HashData(again.ToArray()))
            ? null
            : "the workbook is not deterministic";
    }

    private static string?[] Values(ExportRow row, string[] header, int rowNumber)
    {
        if (row.Fields.Any(f => Array.IndexOf(header, f.Key) < 0))
        {
            // A field with no column would be lost silently; the run fails instead (the registry reports the type only).
            throw new InvalidDataException($"Row {rowNumber} has a field that is not a column of the header.");
        }

        return [.. header.Select(column => row.Fields.FirstOrDefault(f => f.Key == column).Value)];
    }

    private static void CheckHeader(string[] header)
    {
        if (header.Any(string.IsNullOrEmpty) || header.Distinct(StringComparer.Ordinal).Count() != header.Length)
        {
            throw new InvalidDataException("Column names must be non-empty and unique.");
        }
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
