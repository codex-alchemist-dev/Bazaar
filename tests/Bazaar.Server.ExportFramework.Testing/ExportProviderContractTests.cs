using System.Security.Cryptography;
using System.Text;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework.Testing;

/// <summary>
/// The contract every export provider module passes (doc 76 sections 14 and 15 work package 6; the doc 46 <c>Bazaar.Kodo.Testing</c>
/// pattern). A provider's test class derives from it, supplies <see cref="CreateProvider"/> and, where the provider reads a dataset it needs
/// shaped differently, overrides <see cref="Rows"/> or <see cref="Parameters"/>. Every check runs through the real registry, so a provider is
/// tested the way it runs: scope and principal checked first, hashes computed by the framework, archives checked on the way out.
/// </summary>
public abstract class ExportProviderContractTests
{
    private static readonly Principal _owner = Principal.User("owner");

    /// <summary>Creates a fresh provider.</summary>
    protected abstract IExportProvider CreateProvider();

    /// <summary>The records every check exports. Override for a provider that needs particular fields.</summary>
    protected virtual IReadOnlyList<ExportRow> Rows { get; } =
    [
        ExportRow.Of(("id", "1"), ("title", "first"), ("note", null)),
        ExportRow.Of(("id", "2"), ("title", "with, comma and \"quote\"\nand a line break"), ("note", "ünï")),
    ];

    /// <summary>The request parameters every check uses.</summary>
    protected virtual IReadOnlyDictionary<string, string> Parameters { get; } = new Dictionary<string, string>();

    private ExportRequest Request(IExportProvider provider, ExportScope? scope = null, bool token = false, Principal? who = null, IReadOnlyDictionary<string, string>? parameters = null) =>
        new(provider.Id, who ?? _owner, scope ?? ExportScope.Instance, parameters ?? Parameters, token);

    [Fact]
    public void The_provider_declares_a_stable_identity()
    {
        var provider = CreateProvider();

        Assert.False(string.IsNullOrWhiteSpace(provider.Id));
        Assert.Matches(@"^[a-z0-9][a-z0-9._-]*$", provider.Id);
        Assert.Matches(@"^\d+\.\d+\.\d+$", provider.FormatVersion);
        Assert.NotEqual(ExportScopeKinds.None, provider.SupportedScopes);
    }

    [Fact]
    public async Task A_run_through_the_registry_succeeds_with_safe_files_and_matching_hashes()
    {
        var provider = CreateProvider();
        using var rig = new ExportTestRig([provider], Rows);

        var result = await rig.Registry.RunAsync(Request(provider), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.NotEmpty(result.Files);
        Assert.Equal(provider.Id, result.ProviderId);
        Assert.Equal(provider.FormatVersion, result.FormatVersion);
        foreach (var file in result.Files)
        {
            Assert.False(file.Path.StartsWith('/') || file.Path.Contains("..", StringComparison.Ordinal) || file.Path.Contains('\\', StringComparison.Ordinal), file.Path);
            Assert.False(string.IsNullOrWhiteSpace(file.MediaType));
            var bytes = await rig.ReadAsync(result.RunId, file.Path);
            Assert.Equal(file.Bytes, bytes.LongLength);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), file.Sha256);
        }
    }

    [Fact]
    public async Task Text_files_are_utf8_with_lf_line_endings()
    {
        var provider = CreateProvider();
        using var rig = new ExportTestRig([provider], Rows);
        var result = await rig.Registry.RunAsync(Request(provider), CancellationToken.None);
        Assert.True(result.Ok, result.ErrorCode);

        foreach (var file in result.Files.Where(f => IsText(f.MediaType)))
        {
            var bytes = await rig.ReadAsync(result.RunId, file.Path);
            var text = new UTF8Encoding(false, true).GetString(bytes);
            Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no byte order mark: " + file.Path);
        }
    }

    [Fact]
    public async Task The_same_input_gives_the_same_bytes_for_data_files()
    {
        var provider = CreateProvider();
        using var rig = new ExportTestRig([provider], Rows);

        var first = await rig.Registry.RunAsync(Request(provider), CancellationToken.None);
        var second = await rig.Registry.RunAsync(Request(provider), CancellationToken.None);

        // Manifests may carry the run id, so only files whose name does not say manifest are compared.
        var a = first.Files.Where(f => !f.Path.Contains("manifest", StringComparison.OrdinalIgnoreCase)).Select(f => (f.Path, f.Sha256)).ToArray();
        var b = second.Files.Where(f => !f.Path.Contains("manifest", StringComparison.OrdinalIgnoreCase)).Select(f => (f.Path, f.Sha256)).ToArray();
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task An_empty_dataset_still_produces_a_file()
    {
        var provider = CreateProvider();
        using var rig = new ExportTestRig([provider], []);

        var result = await rig.Registry.RunAsync(Request(provider), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.NotEmpty(result.Files);
    }

    [Fact]
    public async Task A_provider_that_can_round_trip_embeds_the_token_and_one_that_cannot_is_refused()
    {
        var provider = CreateProvider();
        using var rig = new ExportTestRig([provider], Rows, signer: new HmacSnapshotSigner(Encoding.UTF8.GetBytes("test-key")));

        var result = await rig.Registry.RunAsync(Request(provider, token: true), CancellationToken.None);

        if (!provider.SupportsRoundTrip)
        {
            Assert.False(result.Ok);
            Assert.Equal(ExportErrorCodes.RoundTripUnsupported, result.ErrorCode);
            return;
        }

        Assert.True(result.Ok, result.ErrorCode);
        Assert.False(string.IsNullOrEmpty(result.RoundTripToken));
        var found = false;
        foreach (var file in result.Files)
        {
            var text = Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, file.Path));
            found |= text.Contains(result.RoundTripToken!, StringComparison.Ordinal);
        }

        Assert.True(found, "the round-trip token must be embedded in the output");
        var check = await RoundTripTokenCodec.VerifyAsync(result.RoundTripToken, new HmacSnapshotSigner(Encoding.UTF8.GetBytes("test-key")), rig.Clock.GetUtcNow(), CancellationToken.None);
        Assert.True(check.Ok, check.ErrorCode);
        Assert.Equal(provider.Id, check.Token!.ProviderId);
    }

    [Fact]
    public async Task A_scope_the_provider_does_not_serve_is_refused_before_it_runs()
    {
        var provider = CreateProvider();
        var unsupported = new[] { ExportScopeKinds.Instance, ExportScopeKinds.Gc, ExportScopeKinds.Project, ExportScopeKinds.Subject }
            .FirstOrDefault(kind => !provider.SupportedScopes.HasFlag(kind));
        if (unsupported == ExportScopeKinds.None)
        {
            return;
        }

        using var rig = new ExportTestRig([provider], Rows);
        var scope = unsupported == ExportScopeKinds.Instance ? ExportScope.Instance : new ExportScope(unsupported.ToString().ToLowerInvariant(), "x");

        var result = await rig.Registry.RunAsync(Request(provider, scope), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ScopeUnsupported, result.ErrorCode);
    }

    [Fact]
    public async Task An_agent_exports_nothing()
    {
        var provider = CreateProvider();
        var policy = new FixedAccessPolicy(true);
        using var rig = new ExportTestRig([provider], Rows, access: policy);

        var result = await rig.Registry.RunAsync(Request(provider, who: Principal.Agent("charles")), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.Forbidden, result.ErrorCode);
        Assert.Equal(0, policy.Calls);
        Assert.Empty(rig.Data.Scopes);
    }

    [Fact]
    public async Task The_self_test_passes_when_the_provider_has_one()
    {
        if (CreateProvider() is IExportProviderSelfTest selfTest)
        {
            Assert.Null(await selfTest.SelfTestAsync(CancellationToken.None));
        }
    }

    private static bool IsText(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || mediaType.EndsWith("/xml", StringComparison.OrdinalIgnoreCase)
        || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
}
