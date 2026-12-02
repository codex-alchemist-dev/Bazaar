using System.Text;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.ExportFramework.Testing;
using Cdax.Core;

namespace Bazaar.Server.Export.Csv.Tests;

/// <summary>The shared provider contract (doc 76 work package 6) for <c>csv.table</c>.</summary>
public sealed class CsvExportProviderContractTests : ExportProviderContractTests
{
    protected override IExportProvider CreateProvider() => new CsvExportProvider();
}

/// <summary>What is particular to CSV: RFC 4180 quoting, the header, the sidecar token and the module's manifest.</summary>
public sealed class CsvExportProviderTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly byte[] _key = Encoding.UTF8.GetBytes("csv-test-key");

    private static ExportRequest Request(bool token = false, params (string Key, string Value)[] parameters) =>
        new(CsvExportProvider.ProviderId, _owner, ExportScope.Instance, parameters.ToDictionary(p => p.Key, p => p.Value), token);

    [Fact]
    public async Task Fields_are_quoted_only_when_they_need_it_and_quotes_are_doubled()
    {
        using var rig = new ExportTestRig(
            [new CsvExportProvider()],
            [
                ExportRow.Of(("id", "1"), ("title", "a,b"), ("note", null)),
                ExportRow.Of(("id", "2"), ("title", "say \"hi\"\nthere"), ("note", "plain")),
            ]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(["table.csv"], result.Files.Select(f => f.Path).ToArray());
        Assert.Equal(
            "id,title,note\n1,\"a,b\",\n2,\"say \"\"hi\"\"\nthere\",plain\n",
            Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "table.csv")));
    }

    [Fact]
    public async Task The_header_comes_from_the_first_record_and_a_missing_field_is_an_empty_cell()
    {
        using var rig = new ExportTestRig(
            [new CsvExportProvider()],
            [ExportRow.Of(("a", "1"), ("b", "2")), ExportRow.Of(("b", "3"))]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.Equal("a,b\n1,2\n,3\n", Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "table.csv")));
    }

    [Fact]
    public async Task A_field_that_is_not_a_column_fails_the_run_instead_of_being_lost()
    {
        using var rig = new ExportTestRig(
            [new CsvExportProvider()],
            [ExportRow.Of(("a", "1")), ExportRow.Of(("a", "2"), ("surprise", "x"))]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
        Assert.Empty(result.Files);
        Assert.DoesNotContain("surprise", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Named_columns_give_an_empty_dataset_its_header()
    {
        using var rig = new ExportTestRig([new CsvExportProvider()], []);

        var result = await rig.Registry.RunAsync(Request(false, ("columns", "id, title")), CancellationToken.None);

        Assert.Equal("id,title\n", Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "table.csv")));
    }

    [Fact]
    public async Task A_round_trip_run_writes_a_sidecar_token_that_verifies_and_is_not_inside_the_table()
    {
        var signer = new HmacSnapshotSigner(_key);
        using var rig = new ExportTestRig([new CsvExportProvider()], [ExportRow.Of(("a", "1"))], signer: signer);

        var result = await rig.Registry.RunAsync(Request(true, ("dataset", "usage")), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(["usage.csv", "usage.bazaar-token"], result.Files.Select(f => f.Path).ToArray());
        var sidecar = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "usage.bazaar-token")).TrimEnd('\n');
        Assert.Equal(result.RoundTripToken, sidecar);
        Assert.DoesNotContain(sidecar, Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "usage.csv")), StringComparison.Ordinal);
        var verified = await RoundTripTokenCodec.VerifyAsync(sidecar, signer, rig.Clock.GetUtcNow(), CancellationToken.None);
        Assert.True(verified.Ok);
        Assert.Equal(result.RunId, verified.Token!.RunId);
    }

    [Fact]
    public async Task A_round_trip_request_without_a_signer_exports_nothing()
    {
        using var rig = new ExportTestRig([new CsvExportProvider()], [ExportRow.Of(("a", "1"))]);

        var result = await rig.Registry.RunAsync(Request(true), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.TokenUnavailable, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_provides_the_format_and_is_off_by_default()
    {
        var manifest = ExportCsvComponent.ManifestDefinition;

        Assert.Equal("export-csv", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["export-framework"], manifest.DependsOn);
        Assert.Equal(["export:csv.table"], manifest.Provides);
        Assert.True(new CsvExportProvider().SupportsRoundTrip);
    }

    [Fact]
    public async Task The_module_health_self_test_runs_the_fixture_and_passes()
    {
        var health = new CsvExportHealth(ExportCsvComponent.ManifestDefinition, new CsvExportProvider());

        var result = await health.SelfTestAsync(Cdax.Kodo.Modules.SelfTestScope.Quick, CancellationToken.None);

        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, result.Status);
    }
}
