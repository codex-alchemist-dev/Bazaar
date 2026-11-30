using System.IO.Compression;
using System.Text;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.ExportFramework.Testing;
using Cdax.Core;

namespace Bazaar.Server.Export.Xlsx.Tests;

/// <summary>The shared provider contract (doc 76 work package 12) for <c>xlsx.table</c>.</summary>
public sealed class XlsxExportProviderContractTests : ExportProviderContractTests
{
    protected override IExportProvider CreateProvider() => new XlsxExportProvider();
}

/// <summary>What is particular to XLSX: raw sheet and summary formulas, text-only cells, the hidden token and the manifest.</summary>
public sealed class XlsxExportProviderTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly byte[] _key = Encoding.UTF8.GetBytes("xlsx-test-key");

    private static ExportRequest Request(bool token = false, params (string Key, string Value)[] parameters) =>
        new(XlsxExportProvider.ProviderId, _owner, ExportScope.Instance, parameters.ToDictionary(p => p.Key, p => p.Value), token);

    private static async Task<(ExportResult Result, byte[] File)> RunAsync(ExportTestRig rig, ExportRequest request)
    {
        var result = await rig.Registry.RunAsync(request, CancellationToken.None);
        Assert.True(result.Ok, result.ErrorCode);
        var path = Assert.Single(result.Files).Path;
        return (result, await rig.ReadAsync(result.RunId, path));
    }

    private static string Part(byte[] file, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
        using var reader = new StreamReader((zip.GetEntry(name) ?? throw new InvalidOperationException(name)).Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task The_data_sheet_round_trips_every_value_as_exact_text()
    {
        ExportRow[] rows =
        [
            ExportRow.Of(("id", "1"), ("title", "a,b"), ("note", null)),
            ExportRow.Of(("id", "2"), ("title", "  padded \"quote\" & <tag>\nline two\r\n"), ("note", "ünï 😀")),
            ExportRow.Of(("id", "3"), ("title", "ctl\u0001char _x0041_ literal"), ("note", "007")),
        ];
        using var rig = new ExportTestRig([new XlsxExportProvider()], rows);

        var (_, file) = await RunAsync(rig, Request());
        var table = XlsxTableReader.Read(new MemoryStream(file));

        Assert.Equal(["id", "title", "note"], table.Header);
        Assert.Null(table.Token);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal((IEnumerable<string?>)["1", "a,b", null], table.Rows[0]);
        Assert.Equal((IEnumerable<string?>)["2", "  padded \"quote\" & <tag>\nline two\r\n", "ünï 😀"], table.Rows[1]);
        Assert.Equal((IEnumerable<string?>)["3", "ctl\u0001char _x0041_ literal", "007"], table.Rows[2]);
    }

    [Fact]
    public async Task A_value_that_starts_with_equals_is_stored_as_text_never_as_a_formula()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "=HYPERLINK(\"http://x\")"))]);

        var (_, file) = await RunAsync(rig, Request());
        var data = Part(file, "xl/worksheets/sheet1.xml");

        Assert.DoesNotContain("<f>", data, StringComparison.Ordinal);
        Assert.Contains("t=\"inlineStr\"", data, StringComparison.Ordinal);
        Assert.Equal("=HYPERLINK(\"http://x\")", XlsxTableReader.Read(new MemoryStream(file)).Rows[0][0]);
    }

    [Fact]
    public async Task The_summary_sheet_holds_formulas_over_the_raw_sheet_with_cached_counts()
    {
        using var rig = new ExportTestRig(
            [new XlsxExportProvider()],
            [ExportRow.Of(("a", "1"), ("b", null)), ExportRow.Of(("a", "2"), ("b", "x")), ExportRow.Of(("a", null), ("b", null))]);

        var (_, file) = await RunAsync(rig, Request());
        var summary = Part(file, "xl/worksheets/sheet2.xml");

        Assert.Contains("<f>COUNTA(Data!A2:A4)</f><v>2</v>", summary, StringComparison.Ordinal);
        Assert.Contains("<f>COUNTA(Data!B2:B4)</f><v>1</v>", summary, StringComparison.Ordinal);
        Assert.Contains("<f>ROWS(Data!B2:B4)-B3</f><v>2</v>", summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Column_letters_past_z_use_two_letter_references()
    {
        var fields = Enumerable.Range(0, 28).Select(i => ($"c{i}", (string?)i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(fields)]);

        var (_, file) = await RunAsync(rig, Request());

        Assert.Contains("r=\"AB2\"", Part(file, "xl/worksheets/sheet1.xml"), StringComparison.Ordinal);
        Assert.Equal("27", XlsxTableReader.Read(new MemoryStream(file)).Rows[0][27]);
    }

    [Fact]
    public async Task A_round_trip_run_hides_a_verifiable_token_that_is_not_on_the_data_sheet()
    {
        var signer = new HmacSnapshotSigner(_key);
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "1"))], signer: signer);

        var (result, file) = await RunAsync(rig, Request(true, ("dataset", "usage")));

        Assert.Equal("usage.xlsx", result.Files[0].Path);
        var table = XlsxTableReader.Read(new MemoryStream(file));
        Assert.Equal(result.RoundTripToken, table.Token);
        Assert.Contains("state=\"hidden\"", Part(file, "xl/workbook.xml"), StringComparison.Ordinal);
        Assert.DoesNotContain(table.Token!, Part(file, "xl/worksheets/sheet1.xml"), StringComparison.Ordinal);
        var verified = await RoundTripTokenCodec.VerifyAsync(table.Token, signer, rig.Clock.GetUtcNow(), CancellationToken.None);
        Assert.True(verified.Ok);
        Assert.Equal(result.RunId, verified.Token!.RunId);
        Assert.Equal(XlsxExportProvider.ProviderId, verified.Token.ProviderId);
    }

    [Fact]
    public async Task A_workbook_with_no_token_reads_back_with_a_null_token_so_reimport_can_reject_it()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "1"))]);

        var (_, file) = await RunAsync(rig, Request(false));

        Assert.Null(XlsxTableReader.Read(new MemoryStream(file)).Token);
        var verified = await RoundTripTokenCodec.VerifyAsync(null, new HmacSnapshotSigner(_key), DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(TokenVerification.Missing, verified.ErrorCode);
    }

    [Fact]
    public async Task A_round_trip_request_without_a_signer_exports_nothing()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "1"))]);

        var result = await rig.Registry.RunAsync(Request(true), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.TokenUnavailable, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task The_provider_itself_refuses_a_token_request_that_arrives_without_a_token()
    {
        var provider = new XlsxExportProvider();
        var ctx = new ExportContext("run", Request(true), new ListExportDataSource([ExportRow.Of(("a", "1"))]), null);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var chunk in provider.GenerateAsync(ctx, CancellationToken.None))
            {
                Assert.NotEqual(0, chunk.Data.Length);
            }
        });
    }

    [Fact]
    public async Task A_field_that_is_not_a_column_fails_the_run_instead_of_being_lost()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "1")), ExportRow.Of(("a", "2"), ("surprise", "x"))]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task A_value_longer_than_a_cell_can_hold_fails_the_run_instead_of_being_cut()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", new string('x', 40_000)))]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
    }

    [Fact]
    public async Task Named_columns_give_an_empty_dataset_its_header()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], []);

        var (_, file) = await RunAsync(rig, Request(false, ("columns", "id, title")));
        var table = XlsxTableReader.Read(new MemoryStream(file));

        Assert.Equal(["id", "title"], table.Header);
        Assert.Empty(table.Rows);
    }

    [Fact]
    public void The_reader_rejects_a_file_that_is_not_a_workbook_and_one_with_too_many_parts()
    {
        Assert.Throws<InvalidDataException>(() => XlsxTableReader.Read(new MemoryStream("not a zip"u8.ToArray())));

        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < 5; i++)
            {
                zip.CreateEntry($"part{i}.xml");
            }
        }

        bytes.Position = 0;
        Assert.Throws<InvalidDataException>(() => XlsxTableReader.Read(bytes, new XlsxReadLimits(MaxEntries: 3)));
    }

    [Fact]
    public async Task A_workbook_saved_again_with_shared_strings_still_reads()
    {
        using var rig = new ExportTestRig([new XlsxExportProvider()], [ExportRow.Of(("a", "x"))]);
        var (_, file) = await RunAsync(rig, Request());
        // Rewrite the data sheet the way a spreadsheet application would: shared strings and a typed number.
        var rewritten = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read))
        using (var target = new ZipArchive(rewritten, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                var text = reader.ReadToEnd();
                if (entry.FullName == "xl/worksheets/sheet1.xml")
                {
                    text = text.Replace("<c r=\"A1\" t=\"inlineStr\"><is><t xml:space=\"preserve\">a</t></is></c>", "<c r=\"A1\" t=\"s\"><v>0</v></c>", StringComparison.Ordinal)
                        .Replace("<c r=\"A2\" t=\"inlineStr\"><is><t xml:space=\"preserve\">x</t></is></c>", "<c r=\"A2\"><v>42</v></c>", StringComparison.Ordinal);
                }

                using var writer = new StreamWriter(target.CreateEntry(entry.FullName).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            using var shared = new StreamWriter(target.CreateEntry("xl/sharedStrings.xml").Open(), new UTF8Encoding(false));
            shared.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>a</t></si></sst>");
        }

        rewritten.Position = 0;
        var table = XlsxTableReader.Read(rewritten);

        Assert.Equal(["a"], table.Header);
        Assert.Equal("42", table.Rows[0][0]);
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_provides_the_format_and_is_off_by_default()
    {
        var manifest = ExportXlsxComponent.ManifestDefinition;

        Assert.Equal("export-xlsx", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["export-framework"], manifest.DependsOn);
        Assert.Equal(["export:xlsx.table"], manifest.Provides);
        Assert.True(new XlsxExportProvider().SupportsRoundTrip);
    }

    [Fact]
    public async Task The_module_health_self_test_runs_the_fixture_and_passes()
    {
        var health = new XlsxExportHealth(ExportXlsxComponent.ManifestDefinition, new XlsxExportProvider());

        var result = await health.SelfTestAsync(Cdax.Kodo.Modules.SelfTestScope.Quick, CancellationToken.None);

        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, result.Status);
    }
}
