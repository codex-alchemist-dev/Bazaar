using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Bazaar.Server.Export.Xlsx;

/// <summary>A table read back from an <c>xlsx.table</c> workbook: its header, its rows and the round-trip token, when there is one.</summary>
/// <param name="Header">The column names from row 1 of the <c>Data</c> sheet.</param>
/// <param name="Rows">The data rows, each as wide as the header. An empty cell is null.</param>
/// <param name="Token">The text of the hidden token cell, or null when the workbook carries none (a stripped token, doc 76 section 6.3).</param>
public sealed record XlsxTable(IReadOnlyList<string> Header, IReadOnlyList<string?[]> Rows, string? Token);

/// <summary>Limits applied while a workbook is read. The file is untrusted input (doc 76 section 6.6).</summary>
/// <param name="MaxEntries">The most archive entries accepted.</param>
/// <param name="MaxEntryBytes">The most uncompressed bytes accepted from one entry.</param>
public sealed record XlsxReadLimits(int MaxEntries = 64, long MaxEntryBytes = 256L * 1024 * 1024)
{
    /// <summary>The defaults.</summary>
    public static XlsxReadLimits Default { get; } = new();
}

/// <summary>
/// Reads the <c>Data</c> sheet and the token cell of a workbook written by <see cref="XlsxExportProvider"/>, including one an
/// application saved again (shared strings, typed cells). It does not interpret formulas: it reads the stored values. It reads the file
/// as untrusted: bounded entry sizes, no DTDs, and a malformed file is an <see cref="InvalidDataException"/>, never a partial table.
/// </summary>
public static class XlsxTableReader
{
    private static readonly XNamespace _main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace _rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace _pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Reads the table and token from <paramref name="workbook"/>.</summary>
    public static XlsxTable Read(Stream workbook, XlsxReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        limits ??= XlsxReadLimits.Default;
        try
        {
            using var zip = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > limits.MaxEntries)
            {
                throw new InvalidDataException("The workbook has too many parts.");
            }

            var book = Load(zip, "xl/workbook.xml", limits);
            var rels = Load(zip, "xl/_rels/workbook.xml.rels", limits);
            var targets = rels.Descendants(_pkg + "Relationship")
                .ToDictionary(r => (string?)r.Attribute("Id") ?? string.Empty, r => ((string?)r.Attribute("Target") ?? string.Empty).TrimStart('/'));
            var shared = ReadSharedStrings(zip, limits);

            string? PathOf(string name)
            {
                var sheet = book.Descendants(_main + "sheet").FirstOrDefault(s => (string?)s.Attribute("name") == name);
                var id = (string?)sheet?.Attribute(_rel + "id");
                if (id is null || !targets.TryGetValue(id, out var target))
                {
                    return null;
                }

                return target.StartsWith("xl/", StringComparison.Ordinal) ? target : "xl/" + target;
            }

            var dataPath = PathOf("Data") ?? throw new InvalidDataException("The workbook has no Data sheet.");
            var cells = ReadCells(Load(zip, dataPath, limits), shared);
            var tokenPath = PathOf(XlsxWorkbookWriter.TokenSheet);
            string? token = null;
            if (tokenPath is not null)
            {
                var tokenCells = ReadCells(Load(zip, tokenPath, limits), shared);
                token = tokenCells.TryGetValue((1, 0), out var text) ? text : null;
            }

            return Build(cells, token);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            throw new InvalidDataException("The file is not a readable workbook.", ex);
        }
    }

    private static XlsxTable Build(Dictionary<(int Row, int Column), string> cells, string? token)
    {
        var width = cells.Keys.Where(k => k.Row == 1).Select(k => k.Column + 1).DefaultIfEmpty(0).Max();
        if (width == 0)
        {
            // An export of an empty dataset with no named columns is an empty sheet; cells without a header row are not a table.
            return cells.Count == 0 ? new XlsxTable([], [], token) : throw new InvalidDataException("The Data sheet has no header row.");
        }

        var header = new string[width];
        for (var c = 0; c < width; c++)
        {
            header[c] = cells.TryGetValue((1, c), out var name) && name.Length > 0
                ? name
                : throw new InvalidDataException("The header row has an empty column name.");
        }

        if (header.Distinct(StringComparer.Ordinal).Count() != header.Length)
        {
            throw new InvalidDataException("The header row repeats a column name.");
        }

        if (cells.Keys.Any(k => k.Column >= width))
        {
            throw new InvalidDataException("A row has a value outside the header's columns.");
        }

        var lastRow = cells.Keys.Select(k => k.Row).Max();
        var rows = new List<string?[]>();
        for (var r = 2; r <= lastRow; r++)
        {
            var row = new string?[width];
            for (var c = 0; c < width; c++)
            {
                row[c] = cells.TryGetValue((r, c), out var value) && value.Length > 0 ? value : null;
            }

            rows.Add(row);
        }

        return new XlsxTable(header, rows, token);
    }

    private static XElement Load(ZipArchive zip, string path, XlsxReadLimits limits)
    {
        var entry = zip.GetEntry(path) ?? throw new InvalidDataException($"The workbook has no part {path}.");
        using var stream = entry.Open();
        using var bounded = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (bounded.Length + read > limits.MaxEntryBytes)
            {
                throw new InvalidDataException($"The part {path} is larger than the limit.");
            }

            bounded.Write(buffer, 0, read);
        }

        bounded.Position = 0;
        using var reader = XmlReader.Create(bounded, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XElement.Load(reader);
    }

    private static List<string> ReadSharedStrings(ZipArchive zip, XlsxReadLimits limits)
    {
        if (zip.GetEntry("xl/sharedStrings.xml") is null)
        {
            return [];
        }

        return [.. Load(zip, "xl/sharedStrings.xml", limits).Elements(_main + "si").Select(TextOf)];
    }

    private static string TextOf(XElement element) =>
        XlsxWorkbookWriter.UnescapeText(string.Concat(element.Descendants(_main + "t").Where(t => t.Parent?.Name != _main + "rPh").Select(t => t.Value)));

    private static Dictionary<(int Row, int Column), string> ReadCells(XElement sheet, List<string> shared)
    {
        var cells = new Dictionary<(int Row, int Column), string>();
        foreach (var cell in sheet.Descendants(_main + "c"))
        {
            var reference = (string?)cell.Attribute("r") ?? throw new InvalidDataException("A cell has no reference.");
            var position = ParseReference(reference);
            var type = (string?)cell.Attribute("t");
            string? value = type switch
            {
                "inlineStr" => cell.Element(_main + "is") is { } inline ? TextOf(inline) : null,
                "s" => shared[int.Parse(cell.Element(_main + "v")?.Value ?? throw new InvalidDataException("A shared string cell has no value."), CultureInfo.InvariantCulture)],
                "b" => cell.Element(_main + "v")?.Value is "1" ? "true" : "false",
                _ => cell.Element(_main + "v") is { } v ? XlsxWorkbookWriter.UnescapeText(v.Value) : null,
            };
            if (value is not null)
            {
                cells[position] = value;
            }
        }

        return cells;
    }

    private static (int Row, int Column) ParseReference(string reference)
    {
        var column = 0;
        var i = 0;
        for (; i < reference.Length && reference[i] is >= 'A' and <= 'Z'; i++)
        {
            column = (column * 26) + (reference[i] - 'A' + 1);
        }

        if (i == 0 || i == reference.Length || column > XlsxWorkbookWriter.MaxColumns)
        {
            throw new InvalidDataException("A cell reference is not valid.");
        }

        var row = int.Parse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture);
        if (row is < 1 or > XlsxWorkbookWriter.MaxRows)
        {
            throw new InvalidDataException("A cell reference is not valid.");
        }

        return (row, column - 1);
    }
}
