using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.ExportFramework.Testing;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework.Tests;

/// <summary>The registry rules of doc 76 sections 5.3, 5.6 and 13 and the testing list of section 14: errors are data, rights first, audit, archives.</summary>
public sealed class ExportRegistryTests
{
    private static readonly Principal _owner = Principal.User("owner");

    private static ExportRequest Request(string provider, Principal? who = null, ExportScope? scope = null, bool token = false) =>
        new(provider, who ?? _owner, scope ?? ExportScope.Instance, new Dictionary<string, string>(), token);

    // ---- unknown, malformed, refused ----

    [Fact]
    public async Task An_unknown_provider_is_an_error_result_and_never_an_exception()
    {
        using var rig = new ExportTestRig([ScriptedProvider.Text("known")]);

        var result = await rig.Registry.RunAsync(Request("nope"), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.UnknownProvider, result.ErrorCode);
        Assert.Empty(result.Files);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == ExportAuditKinds.RunFailed && e.Actor == "user:owner");
    }

    [Fact]
    public async Task A_null_or_incomplete_request_is_an_error_result()
    {
        using var rig = new ExportTestRig([ScriptedProvider.Text("p")]);

        Assert.Equal(ExportErrorCodes.InvalidRequest, (await rig.Registry.RunAsync(null!, CancellationToken.None)).ErrorCode);
        Assert.Equal(ExportErrorCodes.InvalidRequest, (await rig.Registry.RunAsync(Request(" "), CancellationToken.None)).ErrorCode);
        Assert.Equal(ExportErrorCodes.InvalidRequest, (await rig.Registry.RunAsync(Request("p") with { Parameters = null! }, CancellationToken.None)).ErrorCode);
    }

    [Theory]
    [InlineData("gc", null)]
    [InlineData("gc", "")]
    [InlineData("instance", "x")]
    [InlineData("galaxy", "x")]
    [InlineData("project", "bad\u0001id")]
    public async Task A_malformed_scope_is_refused_before_the_provider_or_policy_is_reached(string kind, string? id)
    {
        var provider = ScriptedProvider.Text("p");
        var policy = new FixedAccessPolicy(true);
        using var rig = new ExportTestRig([provider], access: policy);

        var result = await rig.Registry.RunAsync(Request("p", scope: new ExportScope(kind, id)), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.InvalidRequest, result.ErrorCode);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, policy.Calls);
    }

    [Fact]
    public async Task An_agent_exports_nothing_even_when_the_policy_would_allow_it()
    {
        var provider = ScriptedProvider.Text("p");
        var policy = new FixedAccessPolicy(true);
        using var rig = new ExportTestRig([provider], access: policy);

        var result = await rig.Registry.RunAsync(Request("p", Principal.Agent("charles")), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.Forbidden, result.ErrorCode);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, policy.Calls);
        var failed = Assert.Single(rig.Audit.Entries, e => e.Kind == ExportAuditKinds.RunFailed);
        Assert.Equal("agent:charles", failed.Actor);
    }

    [Fact]
    public async Task The_policy_is_asked_with_the_requester_and_scope_before_the_provider_runs()
    {
        var provider = ScriptedProvider.Text("p");
        var policy = new RecordingPolicy();
        using var rig = new ExportTestRig([provider], access: policy);
        var scope = new ExportScope("gc", "gc-1");

        var result = await rig.Registry.RunAsync(Request("p", Principal.User("dom"), scope), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal((Principal.User("dom"), scope), policy.Asked.Single());
        Assert.Equal(1, provider.Calls);
        Assert.Equal(scope, provider.LastContext!.Request.Scope);
    }

    [Fact]
    public async Task A_policy_that_says_no_throws_or_is_missing_refuses_and_the_provider_never_runs()
    {
        var no = ScriptedProvider.Text("p");
        using (var rig = new ExportTestRig([no], access: new FixedAccessPolicy(false)))
        {
            Assert.Equal(ExportErrorCodes.Forbidden, (await rig.Registry.RunAsync(Request("p"), CancellationToken.None)).ErrorCode);
        }

        var thrown = ScriptedProvider.Text("p");
        using (var rig = new ExportTestRig([thrown], access: new ThrowingPolicy()))
        {
            Assert.Equal(ExportErrorCodes.Forbidden, (await rig.Registry.RunAsync(Request("p"), CancellationToken.None)).ErrorCode);
        }

        var missing = ScriptedProvider.Text("p");
        var registry = new ExportRegistry([missing], new ProcessExportRunStore(), new DirectoryExportFileStore(Path.Combine(Path.GetTempPath(), "x-" + Guid.NewGuid().ToString("N"))),
            new ListAuditLog(), null, null, null, new ExportFrameworkOptions());
        Assert.Equal(ExportErrorCodes.Forbidden, (await registry.RunAsync(Request("p"), CancellationToken.None)).ErrorCode);

        Assert.Equal(0, no.Calls + thrown.Calls + missing.Calls);
    }

    [Fact]
    public async Task A_scope_kind_the_provider_does_not_serve_is_refused()
    {
        var provider = new ScriptedProvider("p", (_, _) => ScriptedProvider.One(new ExportChunk("a.txt", "text/plain", new byte[1])), scopes: ExportScopeKinds.Instance);
        using var rig = new ExportTestRig([provider]);

        var result = await rig.Registry.RunAsync(Request("p", scope: new ExportScope("project", "p1")), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.ScopeUnsupported, result.ErrorCode);
        Assert.Equal(0, provider.Calls);
    }

    // ---- failing providers ----

    [Fact]
    public async Task A_provider_that_throws_cannot_break_the_caller_and_its_message_does_not_leak()
    {
        var provider = new ScriptedProvider("p", (_, _) => ScriptedProvider.Throwing(new ExportChunk("a.txt", "text/plain", new byte[] { 1, 2, 3 }), new InvalidOperationException("secret row text")));
        using var rig = new ExportTestRig([provider]);

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
        Assert.Contains("InvalidOperationException", result.ErrorDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.ErrorDetail, StringComparison.Ordinal);
        Assert.Empty(result.Files);
        await Assert.ThrowsAsync<FileNotFoundException>(() => rig.ReadAsync(result.RunId, "a.txt"));
        var run = await rig.Runs.GetAsync(Guid.Parse(result.RunId), CancellationToken.None);
        Assert.Equal(ExportRunState.Failed, run!.State);
        Assert.Equal(ExportErrorCodes.ProviderFailed, run.ErrorCode);
    }

    [Fact]
    public async Task A_provider_that_throws_before_its_first_chunk_is_also_a_result()
    {
        var provider = new ScriptedProvider("p", (_, _) => throw new NotSupportedException("immediately"));
        using var rig = new ExportTestRig([provider]);

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.ProviderFailed, result.ErrorCode);
    }

    [Fact]
    public async Task Cancellation_marks_the_run_incomplete_removes_partial_files_and_propagates()
    {
        using var cts = new CancellationTokenSource();
        var provider = new ScriptedProvider("p", (_, ct) => Cancelling(cts, ct));
        using var rig = new ExportTestRig([provider]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await rig.Registry.RunAsync(Request("p"), cts.Token));

        var run = (await rig.Runs.ListByRequesterAsync(_owner, 10, CancellationToken.None)).Single();
        Assert.Equal(ExportRunState.Incomplete, run.State);
        Assert.Null(await rig.Files.OpenReadAsync(run.RunId, "a.txt", CancellationToken.None));
    }

    private static async IAsyncEnumerable<ExportChunk> Cancelling(CancellationTokenSource cts, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return new ExportChunk("a.txt", "text/plain", new byte[] { 1 });
        await cts.CancelAsync();
        ct.ThrowIfCancellationRequested();
        yield return new ExportChunk("a.txt", "text/plain", new byte[] { 2 });
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/abs.txt")]
    [InlineData("a/../b.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("c:evil.txt")]
    [InlineData("")]
    [InlineData("a//b.txt")]
    public async Task An_unsafe_output_path_fails_the_run_and_writes_nothing(string path)
    {
        var provider = new ScriptedProvider("p", (_, _) => ScriptedProvider.One(new ExportChunk(path, "text/plain", new byte[] { 1 })));
        using var rig = new ExportTestRig([provider]);

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.InvalidOutputPath, result.ErrorCode);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task Writing_the_same_path_twice_fails_the_run()
    {
        var provider = new ScriptedProvider("p", (_, ct) => ScriptedProvider.Many(
        [
            new ExportChunk("a.txt", "text/plain", new byte[] { 1 }),
            new ExportChunk("b.txt", "text/plain", new byte[] { 1 }),
            new ExportChunk("a.txt", "text/plain", new byte[] { 1 }),
        ], ct));
        using var rig = new ExportTestRig([provider]);

        Assert.Equal(ExportErrorCodes.InvalidOutputPath, (await rig.Registry.RunAsync(Request("p"), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_provider_with_no_output_fails_with_no_output()
    {
        var provider = new ScriptedProvider("p", (_, ct) => ScriptedProvider.Many([], ct));
        using var rig = new ExportTestRig([provider]);

        Assert.Equal(ExportErrorCodes.NoOutput, (await rig.Registry.RunAsync(Request("p"), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_run_over_max_run_bytes_fails_and_leaves_no_files()
    {
        var provider = new ScriptedProvider("p", (_, ct) => ScriptedProvider.Many(Enumerable.Range(0, 5).Select(_ => new ExportChunk("a.bin", "application/octet-stream", new byte[100])), ct));
        using var rig = new ExportTestRig([provider], options: new ExportFrameworkOptions { MaxRunBytes = 450 });

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.RunTooLarge, result.ErrorCode);
        Assert.Null(await rig.Files.OpenReadAsync(Guid.Parse(result.RunId), "a.bin", CancellationToken.None));
    }

    // ---- success, hashes, records, audit ----

    [Fact]
    public async Task A_successful_run_reports_hashes_records_the_run_and_audits_start_and_completion_with_the_requester()
    {
        var provider = new ScriptedProvider("p", (_, ct) => ScriptedProvider.Many(
        [
            new ExportChunk("data/a.txt", "text/plain", Encoding.UTF8.GetBytes("hello ")),
            new ExportChunk("data/a.txt", "text/plain", Encoding.UTF8.GetBytes("world")),
            new ExportChunk("b.txt", "text/plain", Encoding.UTF8.GetBytes("b")),
        ], ct));
        using var rig = new ExportTestRig([provider]);
        var scope = new ExportScope("project", "proj-9");

        var result = await rig.Registry.RunAsync(Request("p", Principal.User("dom"), scope), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Null(result.ErrorCode);
        Assert.Equal("1.2.3", result.FormatVersion);
        Assert.Equal(["data/a.txt", "b.txt"], result.Files.Select(f => f.Path).ToArray());
        Assert.Equal(11, result.Files[0].Bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("hello world"u8)), result.Files[0].Sha256);

        var run = await rig.Runs.GetAsync(Guid.Parse(result.RunId), CancellationToken.None);
        Assert.Equal(ExportRunState.Complete, run!.State);
        Assert.Equal(Principal.User("dom"), run.Requester);
        Assert.Equal("project", run.ScopeKind);
        Assert.Equal("proj-9", run.ScopeId);
        Assert.Equal(result.Files, run.Files);
        Assert.NotNull(run.FinishedAt);

        Assert.Equal([ExportAuditKinds.RunStarted, ExportAuditKinds.RunCompleted], rig.Audit.Entries.Select(e => e.Kind).ToArray());
        Assert.All(rig.Audit.Entries, e => Assert.Equal("user:dom", e.Actor));
        var completed = rig.Audit.Entries[1].Payload;
        Assert.Contains(result.Files[0].Sha256, completed, StringComparison.Ordinal);
        Assert.Contains("\"total_bytes\":12", completed, StringComparison.Ordinal);
        Assert.Contains("\"provider\":\"p\"", completed, StringComparison.Ordinal);
        Assert.Contains("\"scope_id\":\"proj-9\"", completed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_audit_log_failing_stops_the_run_before_the_provider_is_called()
    {
        var provider = ScriptedProvider.Text("p");
        using var rig = new ExportTestRig([provider]);
        rig.Audit.Fail = true;

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.AuditUnavailable, result.ErrorCode);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task A_failed_run_is_audited_with_its_error_code()
    {
        var provider = new ScriptedProvider("p", (_, _) => throw new InvalidOperationException("x"));
        using var rig = new ExportTestRig([provider]);

        await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        var failed = Assert.Single(rig.Audit.Entries, e => e.Kind == ExportAuditKinds.RunFailed);
        Assert.Contains(ExportErrorCodes.ProviderFailed, failed.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_provider_gets_the_run_id_the_request_and_the_data_source()
    {
        var provider = ScriptedProvider.Text("p");
        using var rig = new ExportTestRig([provider], [ExportRow.Of(("a", "1"))]);

        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        Assert.Equal(result.RunId, provider.LastContext!.RunId);
        Assert.Same(rig.Data, provider.LastContext.Data);
        Assert.Null(provider.LastContext.RoundTripToken);
    }

    [Fact]
    public async Task Runs_are_independent_and_can_overlap()
    {
        var provider = new ScriptedProvider("p", (ctx, ct) => Slow(ctx, ct));
        using var rig = new ExportTestRig([provider]);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            rig.Registry.RunAsync(Request("p", Principal.User("u" + i)), CancellationToken.None).AsTask()));

        Assert.All(results, r => Assert.True(r.Ok, r.ErrorCode));
        Assert.Equal(8, results.Select(r => r.RunId).Distinct().Count());
        foreach (var result in results)
        {
            Assert.Equal("run " + result.RunId, Encoding.UTF8.GetString(await rig.ReadAsync(result.RunId, "a.txt")));
        }
    }

    private static async IAsyncEnumerable<ExportChunk> Slow(ExportContext ctx, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Delay(20, ct);
        yield return new ExportChunk("a.txt", "text/plain", Encoding.UTF8.GetBytes("run " + ctx.RunId));
    }

    [Fact]
    public void The_list_is_ordered_by_id_and_the_first_provider_with_an_id_wins()
    {
        var first = ScriptedProvider.Text("b");
        using var rig = new ExportTestRig([first, ScriptedProvider.Text("a", roundTrip: true), ScriptedProvider.Text("b", roundTrip: true)]);

        var list = rig.Registry.List();

        Assert.Equal(["a", "b"], list.Select(p => p.Id).ToArray());
        Assert.True(list[0].SupportsRoundTrip);
        Assert.False(list[1].SupportsRoundTrip);
        Assert.Equal("1.2.3", list[0].FormatVersion);
    }

    [Fact]
    public async Task Retention_removes_the_files_of_runs_older_than_the_window()
    {
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        using var rig = new ExportTestRig([ScriptedProvider.Text("p")], clock: clock, options: new ExportFrameworkOptions { RetentionHours = 24 });
        var result = await rig.Registry.RunAsync(Request("p"), CancellationToken.None);

        clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(0, await rig.Registry.PurgeExpiredAsync(CancellationToken.None));
        // The handle is closed again: an open file would keep the run directory from being removed on Windows.
        await using (var still = await rig.Files.OpenReadAsync(Guid.Parse(result.RunId), "out.txt", CancellationToken.None))
        {
            Assert.NotNull(still);
        }

        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await rig.Registry.PurgeExpiredAsync(CancellationToken.None));
        Assert.Null(await rig.Files.OpenReadAsync(Guid.Parse(result.RunId), "out.txt", CancellationToken.None));
    }

    // ---- round-trip token ----

    [Fact]
    public async Task A_round_trip_request_to_a_provider_that_cannot_round_trip_is_refused()
    {
        using var rig = new ExportTestRig([ScriptedProvider.Text("p")], signer: new HmacSnapshotSigner([1, 2, 3]));

        var result = await rig.Registry.RunAsync(Request("p", token: true), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.RoundTripUnsupported, result.ErrorCode);
    }

    [Fact]
    public async Task Without_a_signer_a_round_trip_export_fails_closed_and_never_runs_the_provider()
    {
        var provider = ScriptedProvider.Text("p", roundTrip: true);
        using var rig = new ExportTestRig([provider]);

        var result = await rig.Registry.RunAsync(Request("p", token: true), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.TokenUnavailable, result.ErrorCode);
        Assert.Equal(0, provider.Calls);
        Assert.Null(result.RoundTripToken);
    }

    [Fact]
    public async Task A_signer_that_throws_fails_closed()
    {
        var provider = ScriptedProvider.Text("p", roundTrip: true);
        using var rig = new ExportTestRig([provider], signer: new ThrowingSigner());

        Assert.Equal(ExportErrorCodes.TokenUnavailable, (await rig.Registry.RunAsync(Request("p", token: true), CancellationToken.None)).ErrorCode);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task The_token_is_signed_handed_to_the_provider_expires_after_the_ttl_and_is_audited()
    {
        var signer = new HmacSnapshotSigner(Encoding.UTF8.GetBytes("k"));
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero));
        var provider = ScriptedProvider.Text("p", roundTrip: true);
        using var rig = new ExportTestRig([provider], signer: signer, clock: clock, options: new ExportFrameworkOptions { RoundTripTokenTtlDays = 5 });

        var result = await rig.Registry.RunAsync(Request("p", token: true), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal(result.RoundTripToken, provider.LastContext!.RoundTripToken);
        var ok = await RoundTripTokenCodec.VerifyAsync(result.RoundTripToken, signer, clock.GetUtcNow().AddDays(4), CancellationToken.None);
        Assert.True(ok.Ok);
        Assert.Equal(result.RunId, ok.Token!.RunId);
        Assert.Equal("p", ok.Token.ProviderId);
        Assert.Equal(clock.GetUtcNow().AddDays(5), ok.Token.ExpiresAt);
        var expired = await RoundTripTokenCodec.VerifyAsync(result.RoundTripToken, signer, clock.GetUtcNow().AddDays(5), CancellationToken.None);
        Assert.Equal(TokenVerification.Expired, expired.ErrorCode);

        var run = await rig.Runs.GetAsync(Guid.Parse(result.RunId), CancellationToken.None);
        Assert.Equal(ok.Token.TokenId, run!.TokenId);
        var issued = Assert.Single(rig.Audit.Entries, e => e.Kind == ExportAuditKinds.TokenIssued);
        Assert.Contains(ok.Token.TokenId.ToString(), issued.Payload, StringComparison.Ordinal);
        Assert.Equal("user:owner", issued.Actor);
    }

    // ---- outbound archive check ----

    [Fact]
    public async Task A_well_formed_zip_passes()
    {
        var zip = ScriptedProvider.Zip([("a.txt", Encoding.UTF8.GetBytes("plain text of some length, repeated ".PadRight(500, 'x'))), ("dir/b.txt", Random(500))]);
        using var rig = new ExportTestRig([ZipProvider(zip)]);

        var result = await rig.Registry.RunAsync(Request("zip"), CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
    }

    [Fact]
    public async Task A_zip_with_a_hugely_compressible_entry_is_an_archive_bomb()
    {
        var zip = ScriptedProvider.Zip([("zeros.bin", new byte[5_000_000])]);
        using var rig = new ExportTestRig([ZipProvider(zip)]);

        var result = await rig.Registry.RunAsync(Request("zip"), CancellationToken.None);

        Assert.Equal(ExportErrorCodes.ArchiveBomb, result.ErrorCode);
        Assert.Empty(result.Files);
        Assert.Null(await rig.Files.OpenReadAsync(Guid.Parse(result.RunId), "out.zip", CancellationToken.None));
    }

    [Fact]
    public async Task The_expansion_ratio_is_the_setting_and_not_a_constant()
    {
        var zip = ScriptedProvider.Zip([("text.txt", Encoding.UTF8.GetBytes(new string('a', 100_000)))]);
        using (var tight = new ExportTestRig([ZipProvider(zip)], options: new ExportFrameworkOptions { OutboundMaxExpansionRatio = 10 }))
        {
            Assert.Equal(ExportErrorCodes.ArchiveBomb, (await tight.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
        }

        using var loose = new ExportTestRig([ZipProvider(zip)], options: new ExportFrameworkOptions { OutboundMaxExpansionRatio = 100_000 });
        Assert.True((await loose.Registry.RunAsync(Request("zip"), CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task A_zip_with_too_many_entries_is_an_archive_bomb()
    {
        var zip = ScriptedProvider.Zip(Enumerable.Range(0, 5).Select(i => ($"f{i}.txt", Random(200))));
        using var rig = new ExportTestRig([ZipProvider(zip)], options: new ExportFrameworkOptions { OutboundMaxEntries = 4 });

        Assert.Equal(ExportErrorCodes.ArchiveBomb, (await rig.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_zip_that_expands_past_max_run_bytes_is_an_archive_bomb_even_when_the_ratio_allows_it()
    {
        var zip = ScriptedProvider.Zip([("zeros.bin", new byte[200_000])]);
        var options = new ExportFrameworkOptions { MaxRunBytes = 50_000, OutboundMaxExpansionRatio = 1_000_000 };
        using var rig = new ExportTestRig([ZipProvider(zip)], options: options);

        Assert.Equal(ExportErrorCodes.ArchiveBomb, (await rig.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/abs.txt")]
    [InlineData("a/../../b.txt")]
    public async Task A_zip_entry_that_escapes_its_folder_is_refused(string entryName)
    {
        var zip = ScriptedProvider.Zip([(entryName, Random(100))]);
        using var rig = new ExportTestRig([ZipProvider(zip)]);

        Assert.Equal(ExportErrorCodes.ArchiveBomb, (await rig.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_file_named_zip_that_is_not_a_zip_is_an_invalid_archive()
    {
        using var rig = new ExportTestRig([ZipProvider(Random(300))]);

        Assert.Equal(ExportErrorCodes.ArchiveInvalid, (await rig.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_zip_is_recognised_by_media_type_as_well_as_by_extension()
    {
        var zip = ScriptedProvider.Zip([("zeros.bin", new byte[5_000_000])]);
        var provider = new ScriptedProvider("zip", (_, _) => ScriptedProvider.One(new ExportChunk("bundle.dat", "application/zip", zip)));
        using var rig = new ExportTestRig([provider]);

        Assert.Equal(ExportErrorCodes.ArchiveBomb, (await rig.Registry.RunAsync(Request("zip"), CancellationToken.None)).ErrorCode);
    }

    private static ScriptedProvider ZipProvider(byte[] bytes) =>
        new("zip", (_, _) => ScriptedProvider.One(new ExportChunk("out.zip", "application/zip", bytes)));

    private static byte[] Random(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private sealed class RecordingPolicy : IExportAccessPolicy
    {
        public List<(Principal, ExportScope)> Asked { get; } = [];

        public ValueTask<bool> CanExportAsync(Principal requester, ExportScope scope, CancellationToken ct)
        {
            Asked.Add((requester, scope));
            return ValueTask.FromResult(true);
        }
    }

    private sealed class ThrowingPolicy : IExportAccessPolicy
    {
        public ValueTask<bool> CanExportAsync(Principal requester, ExportScope scope, CancellationToken ct) =>
            throw new InvalidOperationException("policy store down");
    }

    private sealed class ThrowingSigner : ISnapshotSigner
    {
        public ValueTask<SignatureResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct) => throw new InvalidOperationException("kek locked");

        public ValueTask<bool> VerifyAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature, CancellationToken ct) => throw new InvalidOperationException("kek locked");
    }
}
