using System.Text;
using System.Text.Json;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.ExportFramework.Testing;
using Cdax.Core;

namespace Bazaar.Server.Export.Jsonl.Tests;

/// <summary>The shared provider contract (doc 76 work package 6) for <c>jsonl.v1</c>.</summary>
public sealed class JsonlExportProviderContractTests : ExportProviderContractTests
{
    protected override IExportProvider CreateProvider() => new JsonlExportProvider();
}

/// <summary>What is particular to JSON Lines: one object per line, the manifest, parts, and the module's manifest.</summary>
public sealed class JsonlExportProviderTests
{
    private static readonly Principal _owner = Principal.User("owner");

    private static ExportRequest Request(params (string Key, string Value)[] parameters) =>
        new(JsonlExportProvider.ProviderId, _owner, ExportScope.Instance, parameters.ToDictionary(p => p.Key, p => p.Value), false);

    private static IReadOnlyList<ExportRow> Rows(int count) =>
        [.. Enumerable.Range(1, count).Select(i => ExportRow.Of(("id", i.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("text", "row " + i)))];

    [Fact]
    public async Task Each_record_is_one_json_object_per_line_in_source_order()
    {
        using var rig = new ExportTestRig([new JsonlExportProvider()], [ExportRow.Of(("id", "1"), ("note", null)), ExportRow.Of(("id", "2"), ("note", "x\ny"))]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        var lines = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "records.jsonl")).Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal(string.Empty, lines[2]);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("1", first.RootElement.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, first.RootElement.GetProperty("note").ValueKind);
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal("x\ny", second.RootElement.GetProperty("note").GetString());
    }

    [Fact]
    public async Task The_manifest_records_the_schema_version_the_dataset_and_the_row_counts()
    {
        using var rig = new ExportTestRig([new JsonlExportProvider()], Rows(3));

        var result = await rig.Registry.RunAsync(Request(("dataset", "kanban_tasks")), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(["kanban_tasks.jsonl", "manifest.json"], result.Files.Select(f => f.Path).ToArray());
        using var manifest = JsonDocument.Parse(await rig.ReadAsync(result.RunId, "manifest.json"));
        Assert.Equal("jsonl.v1", manifest.RootElement.GetProperty("format").GetString());
        Assert.Equal("1.0.0", manifest.RootElement.GetProperty("schema_version").GetString());
        Assert.Equal("kanban_tasks", manifest.RootElement.GetProperty("dataset").GetString());
        Assert.Equal(3, manifest.RootElement.GetProperty("rows").GetInt64());
        Assert.Equal("instance", manifest.RootElement.GetProperty("scope_kind").GetString());
    }

    [Fact]
    public async Task A_part_is_cut_at_part_bytes_and_the_cut_is_in_the_manifest_with_no_row_split()
    {
        using var rig = new ExportTestRig([new JsonlExportProvider()], Rows(10));

        var result = await rig.Registry.RunAsync(Request(("part_bytes", "60")), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        var parts = result.Files.Where(f => f.Path.EndsWith(".jsonl", StringComparison.Ordinal)).ToArray();
        Assert.True(parts.Length > 1);
        Assert.Equal("records.jsonl", parts[0].Path);
        Assert.Equal("records.0002.jsonl", parts[1].Path);
        var total = 0;
        foreach (var part in parts)
        {
            var text = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, part.Path));
            Assert.EndsWith("\n", text, StringComparison.Ordinal);
            foreach (var line in text.TrimEnd('\n').Split('\n'))
            {
                using var _ = JsonDocument.Parse(line);
                total++;
            }
        }

        Assert.Equal(10, total);
        using var manifest = JsonDocument.Parse(await rig.ReadAsync(result.RunId, "manifest.json"));
        Assert.Equal(parts.Length, manifest.RootElement.GetProperty("parts").GetArrayLength());
        Assert.Equal(10, manifest.RootElement.GetProperty("rows").GetInt64());
    }

    [Theory]
    [InlineData("dataset", "../escape")]
    [InlineData("dataset", "Has Space")]
    [InlineData("dataset", "")]
    [InlineData("part_bytes", "0")]
    [InlineData("part_bytes", "lots")]
    public async Task A_bad_parameter_is_a_result_with_an_error_code_not_an_exception(string key, string value)
    {
        using var rig = new ExportTestRig([new JsonlExportProvider()], Rows(1));

        var result = await rig.Registry.RunAsync(Request((key, value)), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_provides_the_format_and_is_off_by_default()
    {
        var manifest = ExportJsonlComponent.ManifestDefinition;

        Assert.Equal("export-jsonl", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["export-framework"], manifest.DependsOn);
        Assert.Equal(["export:jsonl.v1"], manifest.Provides);
        Assert.Equal(JsonlExportProvider.ProviderId, manifest.Provides[0]["export:".Length..]);
    }

    [Fact]
    public async Task The_module_health_self_test_runs_the_fixture_and_passes()
    {
        var health = new JsonlExportHealth(ExportJsonlComponent.ManifestDefinition, new JsonlExportProvider());

        var result = await health.SelfTestAsync(Cdax.Kodo.Modules.SelfTestScope.Quick, CancellationToken.None);

        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, result.Status);
        Assert.Equal("export-jsonl", health.ModuleId);
    }
}
