using System.Text;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.ExportFramework.Testing;
using Cdax.Core;

namespace Bazaar.Server.Export.Markdown.Tests;

/// <summary>The shared provider contract (doc 76 work package 12) for <c>md.tree</c>.</summary>
public sealed class MarkdownExportProviderContractTests : ExportProviderContractTests
{
    protected override IReadOnlyList<ExportRow> Rows { get; } =
    [
        ExportRow.Of(("path", "notes/one.md"), ("content", "# One\n")),
        ExportRow.Of(("path", "two.md"), ("content", "---\ntitle: Two\n---\nünï [[notes/one]]\n")),
    ];

    protected override IExportProvider CreateProvider() => new MarkdownExportProvider();
}

/// <summary>What is particular to Markdown: byte-for-byte files, front-matter token embedding, path safety and the manifest.</summary>
public sealed class MarkdownExportProviderTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly byte[] _key = Encoding.UTF8.GetBytes("md-test-key");

    private static ExportRequest Request(bool token = false) =>
        new(MarkdownExportProvider.ProviderId, _owner, ExportScope.Instance, new Dictionary<string, string>(), token);

    private static ExportRow File(string path, string content) => ExportRow.Of(("path", path), ("content", content));

    [Fact]
    public async Task Without_a_token_every_file_is_written_byte_for_byte_under_tree()
    {
        const string body = "---\ntitle: T\n---\n\n[[wiki link]]  \n\ttabs and trailing space \n";
        using var rig = new ExportTestRig([new MarkdownExportProvider()], [File("a/b.md", body)]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(["tree/a/b.md"], result.Files.Select(f => f.Path).ToArray());
        Assert.Equal(body, Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "tree/a/b.md")));
    }

    [Fact]
    public async Task A_round_trip_run_adds_a_verifiable_token_to_each_files_front_matter()
    {
        var signer = new HmacSnapshotSigner(_key);
        using var rig = new ExportTestRig(
            [new MarkdownExportProvider()],
            [File("plain.md", "# Plain\n"), File("fm.md", "---\ntitle: X\n---\nbody\n")],
            signer: signer);

        var result = await rig.Registry.RunAsync(Request(true), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        var plain = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "tree/plain.md"));
        var withBlock = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "tree/fm.md"));
        Assert.Equal($"---\nbazaar_snapshot: {result.RoundTripToken}\n---\n# Plain\n", plain);
        Assert.Equal($"---\ntitle: X\nbazaar_snapshot: {result.RoundTripToken}\n---\nbody\n", withBlock);
        var verified = await RoundTripTokenCodec.VerifyAsync(MarkdownExportProvider.ReadToken(withBlock), signer, rig.Clock.GetUtcNow(), CancellationToken.None);
        Assert.True(verified.Ok);
        Assert.Equal(MarkdownExportProvider.ProviderId, verified.Token!.ProviderId);
    }

    [Fact]
    public void An_existing_token_line_is_replaced_not_repeated_and_crlf_files_keep_their_endings()
    {
        var replaced = MarkdownExportProvider.WithToken("---\nbazaar_snapshot: old\ntitle: X\n---\nbody\n", "new");
        Assert.Equal("---\ntitle: X\nbazaar_snapshot: new\n---\nbody\n", replaced);

        var crlf = MarkdownExportProvider.WithToken("---\r\ntitle: X\r\n---\r\nbody\r\n", "new");
        Assert.Equal("---\r\ntitle: X\r\nbazaar_snapshot: new\r\n---\r\nbody\r\n", crlf);
        Assert.Equal("new", MarkdownExportProvider.ReadToken(crlf));
    }

    [Fact]
    public void A_file_without_front_matter_or_with_an_unclosed_block_reads_no_token()
    {
        Assert.Null(MarkdownExportProvider.ReadToken("# no front matter\n"));
        Assert.Null(MarkdownExportProvider.ReadToken("---\nbazaar_snapshot: x\nno closing line\n"));
        Assert.Null(MarkdownExportProvider.ReadToken("---\ntitle: X\n---\nbazaar_snapshot: in the body\n"));
    }

    [Fact]
    public async Task A_round_trip_request_without_a_signer_exports_nothing()
    {
        using var rig = new ExportTestRig([new MarkdownExportProvider()], [File("a.md", "x")]);

        var result = await rig.Registry.RunAsync(Request(true), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.TokenUnavailable, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task The_provider_itself_refuses_a_token_request_that_arrives_without_a_token()
    {
        var provider = new MarkdownExportProvider();
        var ctx = new ExportContext("run", Request(true), new ListExportDataSource([File("a.md", "x")]), null);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var chunk in provider.GenerateAsync(ctx, CancellationToken.None))
            {
                Assert.NotEqual(0, chunk.Path.Length);
            }
        });
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("/abs.md")]
    [InlineData("a/../b.md")]
    [InlineData("a\\b.md")]
    [InlineData("a//b.md")]
    [InlineData("notes.txt")]
    [InlineData(".git/config.md")]
    public async Task An_unsafe_path_fails_the_run_and_writes_no_file(string path)
    {
        using var rig = new ExportTestRig([new MarkdownExportProvider()], [File(path, "x")]);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task A_duplicate_path_or_an_extra_field_fails_the_run()
    {
        using var duplicates = new ExportTestRig([new MarkdownExportProvider()], [File("a.md", "1"), File("a.md", "2")]);
        using var extra = new ExportTestRig([new MarkdownExportProvider()], [ExportRow.Of(("path", "a.md"), ("content", "1"), ("surprise", "x"))]);

        Assert.False((await duplicates.Registry.RunAsync(Request(), CancellationToken.None)).Ok);
        Assert.False((await extra.Registry.RunAsync(Request(), CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task An_empty_dataset_writes_only_the_empty_marker()
    {
        using var rig = new ExportTestRig([new MarkdownExportProvider()], []);

        var result = await rig.Registry.RunAsync(Request(), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(["tree/.bazaar-empty"], result.Files.Select(f => f.Path).ToArray());
        Assert.Equal(0, result.Files[0].Bytes);
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_provides_the_format_and_is_off_by_default()
    {
        var manifest = ExportMarkdownComponent.ManifestDefinition;

        Assert.Equal("export-markdown", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["export-framework"], manifest.DependsOn);
        Assert.Equal(["export:md.tree"], manifest.Provides);
        Assert.True(new MarkdownExportProvider().SupportsRoundTrip);
    }

    [Fact]
    public async Task The_module_health_self_test_runs_the_fixture_and_passes()
    {
        var health = new MarkdownExportHealth(ExportMarkdownComponent.ManifestDefinition, new MarkdownExportProvider());

        var result = await health.SelfTestAsync(Cdax.Kodo.Modules.SelfTestScope.Quick, CancellationToken.None);

        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, result.Status);
    }
}
