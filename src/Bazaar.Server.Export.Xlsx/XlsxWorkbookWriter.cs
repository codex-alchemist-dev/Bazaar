using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Bazaar.Server.Export.Xlsx;

/// <summary>
/// A minimal, dependency-free Office Open XML workbook writer for the <c>xlsx.table</c> provider (doc 76 section 5.2). It writes three
/// sheets: <c>Data</c> (the raw table, every value an inline string so a round trip returns the exact text and a value that starts
/// with <c>=</c> is text, never a formula), <c>Summary</c> (formulas over <c>Data</c>, Resibo's raw-data-plus-formula-summary
/// technique) and, only when a round-trip token is given, a hidden sheet <c>_bazaar</c> holding the token cell (section 6.3). The
/// archive is deterministic: fixed entry times and order, so equal input gives equal bytes.
/// </summary>
internal static class XlsxWorkbookWriter
{
    /// <summary>Excel's row limit, header included.</summary>
    public const int MaxRows = 1_048_576;

    /// <summary>Excel's column limit.</summary>
    public const int MaxColumns = 16_384;

    /// <summary>Excel's limit for the text of one cell.</summary>
    public const int MaxCellChars = 32_767;

    /// <summary>The name of the hidden sheet that carries the token.</summary>
    public const string TokenSheet = "_bazaar";

    /// <summary>The cell on <see cref="TokenSheet"/> that holds the token text.</summary>
    public const string TokenCell = "A1";

    private const string _mainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string _relNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string _pkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string _relType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static readonly string[] _summaryHeader = ["column", "filled cells", "empty cells"];
    private static readonly string[] _fillPatterns = ["none", "gray125"];
    private static readonly DateTimeOffset _entryTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static byte[] Write(IReadOnlyList<string> header, IReadOnlyList<string?[]> rows, string? token)
    {
        if (header.Count > MaxColumns || rows.Count + 1 > MaxRows)
        {
            throw new InvalidDataException("The table is larger than a worksheet can hold.");
        }

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", ContentTypes(token is not null));
            Add(zip, "_rels/.rels", RootRels());
            Add(zip, "xl/workbook.xml", Workbook(token is not null));
            Add(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(token is not null));
            Add(zip, "xl/styles.xml", Styles());
            Add(zip, "xl/worksheets/sheet1.xml", DataSheet(header, rows));
            Add(zip, "xl/worksheets/sheet2.xml", SummarySheet(header, rows));
            if (token is not null)
            {
                // Stored, not deflated: the token stays readable in the file bytes for any tool that looks for it.
                Add(zip, "xl/worksheets/sheet3.xml", TokenSheetXml(token), CompressionLevel.NoCompression);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A1-style column letters for a zero-based index.</summary>
    public static string ColumnName(int index)
    {
        var name = new StringBuilder();
        for (var n = index + 1; n > 0; n = (n - 1) / 26)
        {
            name.Insert(0, (char)('A' + ((n - 1) % 26)));
        }

        return name.ToString();
    }

    /// <summary>
    /// The OOXML text escape: a char XML 1.0 cannot carry (and a carriage return) becomes <c>_xHHHH_</c>, and an underscore that would
    /// start a literal <c>_xHHHH_</c> in the data is escaped too, so reading reverses it exactly.
    /// </summary>
    public static string EscapeText(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '_' && LooksLikeEscape(text, i))
            {
                result.Append("_x005F_");
            }
            else if (c == '\r' || IsInvalidXml(text, i))
            {
                result.Append("_x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>Reverses <see cref="EscapeText"/>.</summary>
    public static string UnescapeText(string text)
    {
        if (!text.Contains("_x", StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && LooksLikeEscape(text, i))
            {
                result.Append((char)int.Parse(text.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 6;
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }

    private static bool LooksLikeEscape(string text, int i)
    {
        if (i + 7 > text.Length || text[i + 1] != 'x' || text[i + 6] != '_')
        {
            return false;
        }

        for (var k = i + 2; k < i + 6; k++)
        {
            if (!char.IsAsciiHexDigit(text[k]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInvalidXml(string text, int i)
    {
        var c = text[i];
        if (c is '\t' or '\n')
        {
            return false;
        }

        if (c < 0x20 || c is '￾' or '￿')
        {
            return true;
        }

        if (char.IsHighSurrogate(c))
        {
            return i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]);
        }

        return char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(text[i - 1]));
    }

    private static void Add(ZipArchive zip, string name, byte[] content, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = _entryTime;
        using var output = entry.Open();
        output.Write(content);
    }

    private static byte[] Xml(Action<XmlWriter> body)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineChars = "\n", Indent = false, CloseOutput = false };
        using (var writer = XmlWriter.Create(stream, settings))
        {
            writer.WriteStartDocument(true);
            body(writer);
        }

        return stream.ToArray();
    }

    private static int SheetCount(bool withToken) => withToken ? 3 : 2;

    private static byte[] ContentTypes(bool withToken) => Xml(w =>
    {
        w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
        Element(w, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
        Element(w, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
        Element(w, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
        Element(w, "Override", ("PartName", "/xl/styles.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"));
        for (var i = 1; i <= SheetCount(withToken); i++)
        {
            Element(w, "Override", ("PartName", $"/xl/worksheets/sheet{i}.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
        }

        w.WriteEndElement();
    });

    private static void Element(XmlWriter w, string name, params (string Name, string Value)[] attributes)
    {
        w.WriteStartElement(name);
        foreach (var (attribute, value) in attributes)
        {
            w.WriteAttributeString(attribute, value);
        }

        w.WriteEndElement();
    }

    private static byte[] RootRels() => Xml(w =>
    {
        w.WriteStartElement("Relationships", _pkgRelNs);
        Element(w, "Relationship", ("Id", "rId1"), ("Type", _relType + "officeDocument"), ("Target", "xl/workbook.xml"));
        w.WriteEndElement();
    });

    private static byte[] WorkbookRels(bool withToken) => Xml(w =>
    {
        w.WriteStartElement("Relationships", _pkgRelNs);
        for (var i = 1; i <= SheetCount(withToken); i++)
        {
            Element(w, "Relationship", ("Id", $"rId{i}"), ("Type", _relType + "worksheet"), ("Target", $"worksheets/sheet{i}.xml"));
        }

        Element(w, "Relationship", ("Id", "rId9"), ("Type", _relType + "styles"), ("Target", "styles.xml"));
        w.WriteEndElement();
    });

    private static byte[] Workbook(bool withToken) => Xml(w =>
    {
        w.WriteStartElement("workbook", _mainNs);
        w.WriteAttributeString("xmlns", "r", null, _relNs);
        w.WriteStartElement("sheets");
        Sheet(w, "Data", 1, hidden: false);
        Sheet(w, "Summary", 2, hidden: false);
        if (withToken)
        {
            Sheet(w, TokenSheet, 3, hidden: true);
        }

        w.WriteEndElement();
        if (withToken)
        {
            w.WriteStartElement("definedNames");
            w.WriteStartElement("definedName");
            w.WriteAttributeString("name", "bazaar_token");
            w.WriteString($"{TokenSheet}!$A$1");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        w.WriteEndElement();
    });

    private static void Sheet(XmlWriter w, string name, int id, bool hidden)
    {
        w.WriteStartElement("sheet");
        w.WriteAttributeString("name", name);
        w.WriteAttributeString("sheetId", id.ToString(CultureInfo.InvariantCulture));
        if (hidden)
        {
            w.WriteAttributeString("state", "hidden");
        }

        w.WriteAttributeString("id", _relNs, $"rId{id}");
        w.WriteEndElement();
    }

    private static byte[] Styles() => Xml(w =>
    {
        w.WriteStartElement("styleSheet", _mainNs);
        w.WriteStartElement("fonts");
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("font");
        Element(w, "sz", ("val", "11"));
        Element(w, "name", ("val", "Calibri"));
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("fills");
        w.WriteAttributeString("count", "2");
        foreach (var pattern in _fillPatterns)
        {
            w.WriteStartElement("fill");
            Element(w, "patternFill", ("patternType", pattern));
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteStartElement("borders");
        w.WriteAttributeString("count", "1");
        Element(w, "border");
        w.WriteEndElement();
        w.WriteStartElement("cellStyleXfs");
        w.WriteAttributeString("count", "1");
        Element(w, "xf");
        w.WriteEndElement();
        w.WriteStartElement("cellXfs");
        w.WriteAttributeString("count", "1");
        Element(w, "xf");
        w.WriteEndElement();
        w.WriteEndElement();
    });

    private static byte[] DataSheet(IReadOnlyList<string> header, IReadOnlyList<string?[]> rows) => Xml(w =>
    {
        w.WriteStartElement("worksheet", _mainNs);
        w.WriteStartElement("sheetData");
        WriteRow(w, 1, header);
        for (var r = 0; r < rows.Count; r++)
        {
            WriteRow(w, r + 2, rows[r]);
        }

        w.WriteEndElement();
        w.WriteEndElement();
    });

    private static byte[] SummarySheet(IReadOnlyList<string> header, IReadOnlyList<string?[]> rows) => Xml(w =>
    {
        // One line per column: its name, and formulas over the raw sheet. Cached values are written too, for readers that do not recalculate.
        var lastRow = Math.Max(rows.Count + 1, 2);
        var rangeRows = lastRow - 1;
        w.WriteStartElement("worksheet", _mainNs);
        w.WriteStartElement("sheetData");
        WriteRow(w, 1, _summaryHeader);
        for (var c = 0; c < header.Count; c++)
        {
            var letter = ColumnName(c);
            var filled = rows.Count(row => !string.IsNullOrEmpty(row[c]));
            var number = (c + 2).ToString(CultureInfo.InvariantCulture);
            w.WriteStartElement("row");
            w.WriteAttributeString("r", number);
            InlineCell(w, "A" + number, header[c]);
            FormulaCell(w, "B" + number, $"COUNTA(Data!{letter}2:{letter}{lastRow})", filled);
            FormulaCell(w, "C" + number, $"ROWS(Data!{letter}2:{letter}{lastRow})-B{number}", rangeRows - filled);
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndElement();
    });

    private static byte[] TokenSheetXml(string token) => Xml(w =>
    {
        w.WriteStartElement("worksheet", _mainNs);
        w.WriteStartElement("sheetData");
        w.WriteStartElement("row");
        w.WriteAttributeString("r", "1");
        InlineCell(w, TokenCell, token);
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
    });

    private static void WriteRow(XmlWriter w, int number, IReadOnlyList<string?> values)
    {
        var rowText = number.ToString(CultureInfo.InvariantCulture);
        w.WriteStartElement("row");
        w.WriteAttributeString("r", rowText);
        for (var c = 0; c < values.Count; c++)
        {
            if (!string.IsNullOrEmpty(values[c]))
            {
                InlineCell(w, ColumnName(c) + rowText, values[c]!);
            }
        }

        w.WriteEndElement();
    }

    private static void InlineCell(XmlWriter w, string reference, string value)
    {
        if (value.Length > MaxCellChars)
        {
            throw new InvalidDataException("A value is longer than a worksheet cell can hold.");
        }

        w.WriteStartElement("c");
        w.WriteAttributeString("r", reference);
        w.WriteAttributeString("t", "inlineStr");
        w.WriteStartElement("is");
        w.WriteStartElement("t");
        w.WriteAttributeString("xml", "space", null, "preserve");
        w.WriteString(EscapeText(value));
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void FormulaCell(XmlWriter w, string reference, string formula, int cached)
    {
        w.WriteStartElement("c");
        w.WriteAttributeString("r", reference);
        w.WriteElementString("f", formula);
        w.WriteElementString("v", cached.ToString(CultureInfo.InvariantCulture));
        w.WriteEndElement();
    }
}
