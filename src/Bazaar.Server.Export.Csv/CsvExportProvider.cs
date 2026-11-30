using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.ExportFramework;

namespace Bazaar.Server.Export.Csv;

/// <summary>
/// The CSV export provider <c>csv.table</c> (doc 76 section 5.2, doc 44 section 4.4): one flat table, UTF-8, header row from the first
/// record, RFC 4180 quoting (a field with a comma, a quote or a line break is quoted, a quote is doubled). Line endings are LF, as
/// doc 44 section 4.1 requires for every export format. It supports a round trip: with a token it writes a sidecar
/// <c>&lt;dataset&gt;.bazaar-token</c> file next to the table (section 6.3). Values are written as they are; a spreadsheet may read a
/// value that starts with <c>=</c> as a formula, which the operator should know when opening an untrusted export (see the report).
/// </summary>
public sealed partial class CsvExportProvider : IExportProvider, IExportProviderSelfTest
{
    /// <summary>The provider id.</summary>
    public const string ProviderId = "csv.table";

    /// <summary>The dataset used when the request names none.</summary>
    public const string DefaultDataset = "table";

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

        // An optional fixed header lets an empty dataset still produce a header row.
        string[]? header = parameters.TryGetValue("columns", out var columns) && columns.Length > 0
            ? columns.Split(',', StringSplitOptions.TrimEntries)
            : null;
        var path = $"{dataset}.csv";
        const string media = "text/csv";
        var wrote = false;

        if (header is not null)
        {
            yield return new ExportChunk(path, media, Line(header));
            wrote = true;
        }

        var rowNumber = 0;
        await foreach (var row in ctx.Data.ReadAsync(dataset, ctx.Request.Scope, ct).ConfigureAwait(false))
        {
            rowNumber++;
            if (header is null)
            {
                header = [.. row.Fields.Select(f => f.Key)];
                yield return new ExportChunk(path, media, Line(header));
            }

            yield return new ExportChunk(path, media, Line(Values(row, header, rowNumber)));
            wrote = true;
        }

        if (!wrote)
        {
            yield return new ExportChunk(path, media, ReadOnlyMemory<byte>.Empty);
        }

        if (ctx.RoundTripToken is { } token)
        {
            yield return new ExportChunk($"{dataset}.bazaar-token", "text/plain", Encoding.UTF8.GetBytes(token + "\n"));
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> SelfTestAsync(CancellationToken ct)
    {
        var fixture = new FixtureSource([
            ExportRow.Of(("id", "1"), ("title", "a,b"), ("note", null)),
            ExportRow.Of(("id", "2"), ("title", "say \"hi\"\nthere"), ("note", "ünï")),
        ]);
        var request = new ExportRequest(ProviderId, Cdax.Core.Principal.System("self-test"), ExportScope.Instance, new Dictionary<string, string>(), true);
        var ctx = new ExportContext("self-test", request, fixture, "v1.fixture.fixture");
        using var table = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var token = new StringBuilder();
        await foreach (var chunk in GenerateAsync(ctx, ct).ConfigureAwait(false))
        {
            if (chunk.Path == $"{DefaultDataset}.csv")
            {
                table.AppendData(chunk.Data.Span);
            }
            else
            {
                token.Append(Encoding.UTF8.GetString(chunk.Data.Span));
            }
        }

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes("id,title,note\n1,\"a,b\",\n2,\"say \"\"hi\"\"\nthere\",ünï\n"));
        if (!table.GetHashAndReset().AsSpan().SequenceEqual(expected))
        {
            return "the fixture table does not match its hash";
        }

        return token.ToString() == "v1.fixture.fixture\n" ? null : "the sidecar token was not written";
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

    private static byte[] Line(IEnumerable<string?> fields)
    {
        var text = new StringBuilder();
        var first = true;
        foreach (var field in fields)
        {
            if (!first)
            {
                text.Append(',');
            }

            first = false;
            Append(text, field);
        }

        text.Append('\n');
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static void Append(StringBuilder text, string? field)
    {
        if (string.IsNullOrEmpty(field))
        {
            return;
        }

        if (field.AsSpan().IndexOfAny(",\"\r\n") < 0)
        {
            text.Append(field);
            return;
        }

        text.Append('"').Append(field.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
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
