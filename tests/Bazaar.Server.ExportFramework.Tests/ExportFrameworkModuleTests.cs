using Bazaar.Degradation;
using System.Text;
using System.Text.Json;
using Bazaar.Server.ExportFramework.Testing;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ExportFramework.Tests;

/// <summary>The component manifest (doc 76 section 5.1), the settings (5.5), the options floors, the migration (5.4) and the composition.</summary>
public sealed class ExportFrameworkModuleTests
{
    [Fact]
    public void The_manifest_matches_the_doc()
    {
        var manifest = ExportFrameworkComponent.ManifestDefinition;

        Assert.Equal("export-framework", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["audit"], manifest.DependsOn);
        Assert.Equal(["portability", "reimport", "narrative", "kodo", "degradation"], manifest.Soft);
        Assert.Equal("export_framework", manifest.MigrationNamespace);
        Assert.Equal(ExportFrameworkComponent.MigrationProvider, manifest.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.TagList);
        Assert.Equal("Bazaar:ExportFramework", ExportFrameworkOptions.SectionName);
    }

    [Fact]
    public void The_export_run_migration_is_embedded_under_the_component_namespace_and_follows_the_doc()
    {
        var assembly = typeof(ExportFrameworkComponent).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("export_framework.0001_export_run.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        var sql = reader.ReadToEnd();

        Assert.Contains("CREATE TABLE export_run", sql, StringComparison.Ordinal);
        Assert.Contains("CHECK (state IN ('queued','running','complete','failed','incomplete'))", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE INDEX export_run_requester ON export_run (requester, started_at DESC)", sql, StringComparison.Ordinal);
    }

    // ---- settings ----

    private static SettingEvaluation Evaluate(SettingDefinition definition, string json, SettingRole role = SettingRole.Operator)
    {
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(new SettingActor(Principal.User("test"), role), doc.RootElement);
    }

    [Fact]
    public void The_contribution_registers_the_doc_keys_with_the_doc_defaults()
    {
        var names = new ExportFrameworkSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            [
                "export.allow_plaintext_personal", "export.max_run_bytes", "export.outbound_max_entries",
                "export.outbound_max_expansion_ratio", "export.retention_hours", "export.round_trip_token_ttl_days",
            ],
            names);
        Assert.All(ExportFrameworkSettings.All, d => Assert.Equal(SettingScope.Install, d.Scope));
        Assert.Equal(10L * 1024 * 1024 * 1024, ExportFrameworkSettings.MaxRunBytes.Default);
        Assert.Equal(24, ExportFrameworkSettings.RetentionHours.Default);
        Assert.Equal(100, ExportFrameworkSettings.OutboundMaxExpansionRatio.Default);
        Assert.Equal(90, ExportFrameworkSettings.RoundTripTokenTtlDays.Default);
        Assert.False(ExportFrameworkSettings.AllowPlaintextPersonal.Default);
    }

    [Theory]
    [InlineData("export.retention_hours", "1", true)]
    [InlineData("export.retention_hours", "0", false)]
    [InlineData("export.outbound_max_expansion_ratio", "10", true)]
    [InlineData("export.outbound_max_expansion_ratio", "9", false)]
    [InlineData("export.round_trip_token_ttl_days", "1", true)]
    [InlineData("export.round_trip_token_ttl_days", "0", false)]
    [InlineData("export.max_run_bytes", "10737418240", true)]
    [InlineData("export.max_run_bytes", "0", false)]
    [InlineData("export.outbound_max_entries", "0", false)]
    [InlineData("export.retention_hours", "\"24\"", false)]
    public void A_value_below_its_floor_or_of_the_wrong_type_is_rejected(string key, string json, bool accepted)
    {
        var definition = ExportFrameworkSettings.All.Single(d => d.Name == key);

        var outcome = Evaluate(definition, json).Outcome;

        Assert.Equal(accepted ? SettingWriteOutcome.Accepted : SettingWriteOutcome.Rejected, outcome);
    }

    [Fact]
    public void The_plaintext_personal_reference_needs_the_owner_and_is_held_for_approval()
    {
        var key = ExportFrameworkSettings.AllowPlaintextPersonal;

        Assert.Equal(SettingWriteOutcome.Rejected, Evaluate(key, "true", SettingRole.Operator).Outcome);
        var owner = Evaluate(key, "true", SettingRole.Owner);
        Assert.Equal(SettingWriteOutcome.PendingApproval, owner.Outcome);
        Assert.Equal(ApprovalTier.Tier2, owner.ApprovalTier);
    }

    // ---- options ----

    private static ExportFrameworkOptions Options(params (string Key, string Value)[] values) =>
        ExportFrameworkOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => "Bazaar:ExportFramework:" + v.Key, v => (string?)v.Value))
            .Build());

    [Fact]
    public void The_options_default_to_the_doc_values()
    {
        var options = Options();

        Assert.Equal(ExportFrameworkOptions.DefaultMaxRunBytes, options.MaxRunBytes);
        Assert.Equal(24, options.RetentionHours);
        Assert.Equal(100, options.OutboundMaxExpansionRatio);
        Assert.Equal(90, options.RoundTripTokenTtlDays);
    }

    [Fact]
    public void A_configured_value_below_its_floor_is_raised_to_the_floor_and_junk_falls_back_to_the_default()
    {
        var options = Options(("RetentionHours", "0"), ("OutboundMaxExpansionRatio", "3"), ("RoundTripTokenTtlDays", "0"), ("MaxRunBytes", "junk"), ("OutboundMaxEntries", "-5"));

        Assert.Equal(1, options.RetentionHours);
        Assert.Equal(10, options.OutboundMaxExpansionRatio);
        Assert.Equal(1, options.RoundTripTokenTtlDays);
        Assert.Equal(ExportFrameworkOptions.DefaultMaxRunBytes, options.MaxRunBytes);
        Assert.Equal(ExportFrameworkOptions.DefaultMaxEntries, options.OutboundMaxEntries);
        Assert.Equal(int.MaxValue, Options(("RetentionHours", "99999999999")).RetentionHours);
    }

    // ---- round-trip token codec ----

    private static readonly RoundTripToken _token = new(Guid.NewGuid(), Guid.NewGuid().ToString("D"), "csv.table", DateTimeOffset.UnixEpoch.AddDays(100), DateTimeOffset.UnixEpoch.AddDays(190));

    private static async Task<string> Issue(ISnapshotSigner signer) => (await RoundTripTokenCodec.IssueAsync(_token, signer, CancellationToken.None)).Text!;

    [Fact]
    public async Task A_token_signed_by_the_instance_key_verifies_until_it_expires()
    {
        var signer = new HmacSnapshotSigner(Encoding.UTF8.GetBytes("instance"));
        var text = await Issue(signer);

        var ok = await RoundTripTokenCodec.VerifyAsync(text, signer, _token.IssuedAt.AddDays(1), CancellationToken.None);
        Assert.True(ok.Ok);
        Assert.Equal(_token, ok.Token);
        Assert.Equal(TokenVerification.Expired, (await RoundTripTokenCodec.VerifyAsync(text, signer, _token.ExpiresAt, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_stripped_token_is_missing_and_never_a_pass()
    {
        var signer = new HmacSnapshotSigner([1]);

        Assert.Equal(TokenVerification.Missing, (await RoundTripTokenCodec.VerifyAsync(null, signer, DateTimeOffset.UnixEpoch, CancellationToken.None)).ErrorCode);
        Assert.Equal(TokenVerification.Missing, (await RoundTripTokenCodec.VerifyAsync("", signer, DateTimeOffset.UnixEpoch, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_token_signed_with_another_key_or_with_an_edited_payload_is_rejected()
    {
        var genuine = new HmacSnapshotSigner(Encoding.UTF8.GetBytes("instance"));
        var forger = new HmacSnapshotSigner(Encoding.UTF8.GetBytes("someone else"));
        var now = _token.IssuedAt.AddDays(1);

        Assert.Equal(TokenVerification.SignatureInvalid, (await RoundTripTokenCodec.VerifyAsync(await Issue(forger), genuine, now, CancellationToken.None)).ErrorCode);

        // A forger who picks their own run id and reuses a genuine signature.
        var parts = (await Issue(genuine)).Split('.');
        var edited = RoundTripTokenCodec.Encode(_token with { RunId = "another-run" });
        var spliced = $"v1.{Convert.ToBase64String(edited).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.{parts[2]}";
        Assert.Equal(TokenVerification.SignatureInvalid, (await RoundTripTokenCodec.VerifyAsync(spliced, genuine, now, CancellationToken.None)).ErrorCode);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("v1.only-two")]
    [InlineData("v2.AAAA.AAAA")]
    [InlineData("v1.!!!.!!!")]
    [InlineData("v1.AAAA.AAAA")]
    [InlineData("v1.e30.AAAA")]
    public async Task A_malformed_token_is_rejected_without_throwing(string text)
    {
        var result = await RoundTripTokenCodec.VerifyAsync(text, new HmacSnapshotSigner([1]), DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(TokenVerification.Malformed, result.ErrorCode);
    }

    [Fact]
    public async Task The_null_signer_signs_nothing_and_verifies_nothing()
    {
        var (text, code) = await RoundTripTokenCodec.IssueAsync(_token, NullSnapshotSigner.Instance, CancellationToken.None);
        Assert.Null(text);
        Assert.Equal(NullSnapshotSigner.SignerUnavailable, code);

        var genuine = await Issue(new HmacSnapshotSigner([7]));
        Assert.Equal(TokenVerification.SignatureInvalid, (await RoundTripTokenCodec.VerifyAsync(genuine, NullSnapshotSigner.Instance, _token.IssuedAt, CancellationToken.None)).ErrorCode);
    }

    // ---- composition and health ----

    private static (ServiceProvider Services, string Directory) Compose(IEnumerable<IExportProvider> providers, bool withAudit = true)
    {
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-export-compose-" + Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:ExportFramework:StoragePath"] = directory })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IExportRunStore, ProcessExportRunStore>();
        if (withAudit)
        {
            services.AddSingleton<IAuditLog>(new ListAuditLog());
        }

        foreach (var provider in providers)
        {
            services.AddSingleton(provider);
        }

        new ExportFrameworkComponent().AddServices(services, configuration);
        return (services.BuildServiceProvider(), directory);
    }

    [Fact]
    public async Task The_component_wires_a_registry_that_runs_a_provider_and_is_fail_closed_without_a_policy()
    {
        var (services, directory) = Compose([ScriptedProvider.Text("p")]);
        try
        {
            var registry = services.GetRequiredService<IExportRegistry>();
            Assert.Equal(["p"], registry.List().Select(p => p.Id).ToArray());

            var result = await registry.RunAsync(new ExportRequest("p", Principal.User("owner"), ExportScope.Instance, new Dictionary<string, string>(), false), CancellationToken.None);

            Assert.Equal(ExportErrorCodes.Forbidden, result.ErrorCode);
            Assert.Contains(services.GetServices<ISettingContribution>(), c => c is ExportFrameworkSettingContribution);
        }
        finally
        {
            await services.DisposeAsync();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task With_no_database_the_run_store_refuses_and_the_registry_refuses_the_run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-export-nodb-" + Guid.NewGuid().ToString("N"));
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddSingleton<IAuditLog>(new ListAuditLog());
        services.AddSingleton<IExportAccessPolicy>(new FixedAccessPolicy(true));
        services.AddSingleton<IExportProvider>(ScriptedProvider.Text("p"));
        new ExportFrameworkComponent().AddServices(services, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:ExportFramework:StoragePath"] = directory }).Build());
        await using var provider = services.BuildServiceProvider();
        try
        {
            var store = Assert.IsType<UnavailableExportRunStore>(provider.GetRequiredService<IExportRunStore>());
            Assert.Empty(await store.ListFinishedBeforeAsync(DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
            Assert.Contains("database", Assert.Single(parts.Snapshot()).Reason);

            var result = await provider.GetRequiredService<IExportRegistry>().RunAsync(
                new ExportRequest("p", Principal.User("owner"), ExportScope.Instance, new Dictionary<string, string>(), false), CancellationToken.None);

            Assert.False(result.Ok);
            Assert.Equal(ExportErrorCodes.AuditUnavailable, result.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task With_an_access_policy_registered_the_same_wiring_exports()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-export-compose-" + Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new ListAuditLog());
        services.AddSingleton<IExportRunStore, ProcessExportRunStore>();
        services.AddSingleton<IExportAccessPolicy>(new FixedAccessPolicy(true));
        services.AddSingleton<IExportProvider>(ScriptedProvider.Text("p"));
        new ExportFrameworkComponent().AddServices(services, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:ExportFramework:StoragePath"] = directory }).Build());
        await using var provider = services.BuildServiceProvider();
        try
        {
            var result = await provider.GetRequiredService<IExportRegistry>().RunAsync(
                new ExportRequest("p", Principal.User("owner"), ExportScope.Instance, new Dictionary<string, string>(), false), CancellationToken.None);

            Assert.True(result.Ok, result.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static IModuleHealth HealthOf(ServiceProvider services) =>
        services.GetServices<IModuleHealth>().Last(h => h.ModuleId == "export-framework");

    [Fact]
    public async Task Readiness_fails_with_no_provider_and_passes_with_one_and_the_dependencies_are_the_manifests()
    {
        var (empty, emptyDir) = Compose([]);
        var (one, oneDir) = Compose([ScriptedProvider.Text("p")]);
        try
        {
            Assert.Equal(HealthStatus.Fail, (await HealthOf(empty).ReadinessAsync(CancellationToken.None)).Status);
            var ready = await HealthOf(one).ReadinessAsync(CancellationToken.None);
            Assert.Equal(HealthStatus.Pass, ready.Status);
            Assert.Equal("1", ready.Facts!["providers"]);
            Assert.Equal(HealthStatus.Pass, (await HealthOf(one).LivenessAsync(CancellationToken.None)).Status);
            var dependencies = HealthOf(one).Dependencies;
            Assert.Contains(dependencies, d => d is { Id: "audit", Kind: DependencyKind.Hard });
            Assert.Contains(dependencies, d => d is { Id: "narrative", Kind: DependencyKind.Soft });
        }
        finally
        {
            await empty.DisposeAsync();
            await one.DisposeAsync();
            foreach (var dir in new[] { emptyDir, oneDir }.Where(Directory.Exists))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task The_self_test_is_unknown_with_no_fixture_passes_with_fixtures_and_fails_when_one_fails()
    {
        var good = ScriptedProvider.Text("good");
        var bad = ScriptedProvider.Text("bad");
        bad.SelfTestProblem = "hash differs";

        var (unknownSvc, d1) = Compose([ScriptedProviderWithoutSelfTest.Create()]);
        var (passSvc, d2) = Compose([good]);
        var (failSvc, d3) = Compose([good, bad]);
        try
        {
            Assert.Equal(HealthStatus.Unknown, (await HealthOf(unknownSvc).SelfTestAsync(SelfTestScope.Quick, CancellationToken.None)).Status);
            Assert.Equal(HealthStatus.Pass, (await HealthOf(passSvc).SelfTestAsync(SelfTestScope.Quick, CancellationToken.None)).Status);
            var failed = await HealthOf(failSvc).SelfTestAsync(SelfTestScope.Quick, CancellationToken.None);
            Assert.Equal(HealthStatus.Fail, failed.Status);
            Assert.Contains("bad", failed.Reason, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var svc in new[] { unknownSvc, passSvc, failSvc })
            {
                await svc.DisposeAsync();
            }

            foreach (var dir in new[] { d1, d2, d3 }.Where(Directory.Exists))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void The_abstractions_assembly_references_only_the_core_kernel_and_the_framework()
    {
        var references = typeof(IExportProvider).Assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n != "mscorlib" && n != "netstandard").ToArray();

        Assert.Equal(["Cdax.Core"], references);
    }

    private sealed class ScriptedProviderWithoutSelfTest : IExportProvider
    {
        public static ScriptedProviderWithoutSelfTest Create() => new();

        public string Id => "plain";

        public string FormatVersion => "1.0.0";

        public bool SupportsRoundTrip => false;

        public ExportScopeKinds SupportedScopes => ExportScopeKinds.All;

        public IAsyncEnumerable<ExportChunk> GenerateAsync(ExportContext ctx, CancellationToken ct) => ScriptedProvider.One(new ExportChunk("a", "text/plain", new byte[1]));
    }

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}
