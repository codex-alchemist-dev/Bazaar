using System.Security.Cryptography;
using Bazaar.Server.Compliance;
using Bazaar.Server.Compliance.Export;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.InstanceIdentity;
using Bazaar.Server.Portability.Verifier;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability.Personal.Tests;

public sealed class PersonalExportTests : IDisposable
{
    private static readonly Guid _person = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid _erased = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
    private static string Subject(Guid id) => id.ToString("N");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeSource _source = new();
    private readonly FakeCodec _codec = new();
    private readonly CapturingAuditLog _audit = new();
    private readonly TestSettingStore _settings = new();
    private readonly TempDir _dir = new();
    private readonly EcdsaManifestSigner _signer = new();
    private const string _secretText = "my private diary line";

    public void Dispose()
    {
        _signer.Dispose();
        _dir.Dispose();
    }

    private ServiceProvider Build(bool outputConfigured = true, bool withSource = true, bool exportFirst = false, bool withSigner = true, bool withInstance = true, IInstanceIdSource? instanceSource = null)
    {
        if (outputConfigured)
            _settings.Values[ComplianceExportSettings.OutputDirectory.Name] = _dir.Path;
        var services = new ServiceCollection();
        if (withInstance)
            _settings.Values[ComplianceExportSettings.InstanceId.Name] = "inst-1";
        if (withSigner)
            services.AddSingleton<IBundleManifestSigner>(_signer);
        if (instanceSource is not null)
            services.AddSingleton(instanceSource);
        services.AddSingleton<IAuditLog>(_audit);
        services.AddSingleton<ISettingStore>(_settings);
        services.AddSingleton<IGcBodyCodec>(_codec);
        if (withSource)
            services.AddSingleton<IPersonalFieldSource>(_source);
        var config = new ConfigurationBuilder().Build();
        if (exportFirst)
        {
            new ComplianceExportComponent().AddServices(services, config);
            new ComplianceComponent().AddServices(services, config);
        }
        else
        {
            new ComplianceComponent().AddServices(services, config);
            new ComplianceExportComponent().AddServices(services, config);
        }

        new PortabilityPersonalComponent().AddServices(services, config);
        return services.BuildServiceProvider();
    }

    private Guid Seed()
    {
        var key = _codec.NewKey();
        _source.Subjects.Add(new PersonalSubjectState(Subject(_person), false));
        _source.Envelopes[Subject(_person)] = [_codec.Seal("gc.message_body.a", key, _secretText), _codec.Seal("gc.message_body.b", key, "second")];
        return key;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_adapter_replaces_the_fail_closed_default_in_either_registration_order(bool exportFirst)
    {
        using var sp = Build(exportFirst: exportFirst);

        Assert.IsType<PersonalDataSubjectExporter>(sp.GetRequiredService<IDataSubjectExporter>());
        Assert.Single(sp.GetServices<IDataSubjectExporter>());
    }

    [Fact]
    public void A_host_exporter_registered_before_is_kept()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDataSubjectExporter, UnavailableDataSubjectExporterSubclassForTest>();
        new ComplianceExportComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.IsType<UnavailableDataSubjectExporterSubclassForTest>(services.BuildServiceProvider().GetRequiredService<IDataSubjectExporter>());
    }

    private sealed class UnavailableDataSubjectExporterSubclassForTest : IDataSubjectExporter
    {
        public Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default) =>
            Task.FromResult(DataSubjectExportResult.Refused("x"));
    }

    [Fact]
    public async Task Export_round_trip_writes_ciphertext_envelopes_only()
    {
        var key = Seed();
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.True(result.Succeeded);
        Assert.StartsWith("personal-", result.ResultRef);
        var root = Path.Combine(_dir.Path, result.ResultRef!);
        var enc = await File.ReadAllLinesAsync(Path.Combine(root, "personal", Subject(_person) + ".enc.jsonl"), Ct);
        Assert.Equal(2, enc.Length);
        Assert.Equal(2, result.FileCount);
        var all = string.Concat(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain(_secretText, all, StringComparison.Ordinal);
        Assert.Contains(key.ToString("D"), all, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "personal", Subject(_person) + ".json")));
        Assert.Equal(0, _codec.Opens);
        Assert.Equal(0, _codec.Seals);
    }

    [Fact]
    public async Task An_erased_subject_returns_a_tombstone_result_and_no_envelope_is_read()
    {
        _source.Subjects.Add(new PersonalSubjectState(Subject(_erased), true, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_erased, "owner", Ct);

        Assert.True(result.Succeeded);
        Assert.StartsWith(PersonalDataSubjectExporter.TombstonePrefix, result.ResultRef);
        Assert.Empty(_source.ReadFor);
        Assert.Equal(0, _codec.Opens);
        Assert.True(File.Exists(Path.Combine(_dir.Path, result.ResultRef!, "personal", Subject(_erased) + ".tombstone.json")));
    }

    [Fact]
    public async Task An_unknown_person_is_refused()
    {
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(Guid.NewGuid(), "owner", Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(PersonalDataSubjectExporter.ReasonSubjectUnknown, result.RefusalReason);
        Assert.False(Directory.Exists(_dir.Path));
    }

    [Fact]
    public async Task Without_an_output_directory_it_refuses_before_reading_anything()
    {
        Seed();
        using var sp = Build(outputConfigured: false);

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonOutputNotConfigured, result.RefusalReason);
        Assert.Empty(_source.ReadFor);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Without_a_source_it_refuses_as_not_configured()
    {
        using var sp = Build(withSource: false);

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonNotConfigured, result.RefusalReason);
    }

    [Fact]
    public async Task A_failing_audit_log_refuses_the_export_and_writes_nothing()
    {
        Seed();
        _audit.Fail = true;
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("export_refused_audit_unavailable", result.RefusalReason);
        Assert.False(Directory.Exists(_dir.Path));
    }

    [Fact]
    public async Task The_audit_entry_holds_ids_and_flags_but_no_value_field_or_key()
    {
        var key = Seed();
        using var sp = Build();

        await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(PersonalExportAuditRecord.ExportKind, entry.Kind);
        Assert.Contains(Subject(_person), entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(_secretText, entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("gc.message_body", entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(key.ToString("D"), entry.Payload, StringComparison.Ordinal);
        Assert.Contains("\"plaintext\":false", entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plaintext_is_refused_when_the_setting_is_off_and_nothing_is_decrypted()
    {
        Seed();
        using var sp = Build();
        var exporter = sp.GetRequiredService<PersonalFieldExporter>();
        var scope = new PersonalExportScope("owner", PersonalExportRole.Owner, IsOwnerSession: true, IncludePlaintext: true);

        var ex = await Assert.ThrowsAsync<PersonalExportRefusedException>(() => exporter.ExportAsync(scope, Ct));

        Assert.Equal(PersonalExportRefusal.PlaintextSettingOff, ex.Reason);
        Assert.Equal(0, _codec.Opens);
        Assert.Contains(_audit.Entries, e => e.Kind == PersonalExportAuditRecord.RefusedKind);
    }

    [Fact]
    public async Task Plaintext_with_the_setting_on_decrypts_with_existing_keys_and_never_creates_one()
    {
        Seed();
        _settings.Values[PersonalExportSettings.AllowPlaintextPersonal.Name] = true;
        using var sp = Build();
        var exporter = sp.GetRequiredService<PersonalFieldExporter>();
        var scope = new PersonalExportScope("owner", PersonalExportRole.Owner, IsOwnerSession: true, IncludePlaintext: true);

        var result = await exporter.ExportAsync(scope, Ct);

        var plain = result.Files.Single(f => f.Path == "personal/" + Subject(_person) + ".json");
        Assert.Contains(_secretText, System.Text.Encoding.UTF8.GetString(plain.Content), StringComparison.Ordinal);
        Assert.Equal(2, _codec.Opens);
        Assert.Equal(0, _codec.Seals);
        Assert.Contains(_audit.Entries, e => e.Kind == PersonalExportAuditRecord.PlaintextKind);
        Assert.DoesNotContain(_audit.Entries, e => e.Payload.Contains(_secretText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plaintext_with_a_destroyed_key_is_refused_and_still_creates_no_key()
    {
        var key = Seed();
        _codec.Destroy(key);
        _settings.Values[PersonalExportSettings.AllowPlaintextPersonal.Name] = true;
        using var sp = Build();
        var scope = new PersonalExportScope("owner", PersonalExportRole.Owner, IsOwnerSession: true, IncludePlaintext: true);

        var ex = await Assert.ThrowsAsync<PersonalExportRefusedException>(() => sp.GetRequiredService<PersonalFieldExporter>().ExportAsync(scope, Ct));

        Assert.Equal(PersonalExportRefusal.PlaintextUnavailable, ex.Reason);
        Assert.Equal(0, _codec.Seals);
    }

    [Fact]
    public void The_plaintext_setting_defaults_off_and_turning_it_on_needs_approval()
    {
        Assert.False(PersonalExportSettings.AllowPlaintextPersonal.Default);
        Assert.Equal("portability.export.allow_plaintext_personal", PersonalExportSettings.AllowPlaintextPersonal.Name);
        Assert.Equal(SettingRole.Owner, PersonalExportSettings.AllowPlaintextPersonal.WhoMayChange);
    }

    [Fact]
    public async Task The_directory_output_refuses_a_name_that_leaves_the_export_root()
    {
        _settings.Values[ComplianceExportSettings.OutputDirectory.Name] = _dir.Path;
        var output = new DirectoryPersonalExportOutput(_settings);

        // A unique name, so a folder that already sits beside the export root (the shared temp folder is not empty) cannot fake an escape.
        var name = "escape-" + Guid.NewGuid().ToString("N");

        await Assert.ThrowsAsync<ArgumentException>(() => output.BeginAsync("../" + name, Ct));

        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "..", name)));
    }

    private async Task<(string Root, VerifyReport Report)> ExportAndVerifyAsync()
    {
        Seed();
        using var sp = Build();
        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);
        Assert.True(result.Succeeded, result.RefusalReason);
        var root = Path.Combine(_dir.Path, result.ResultRef!);
        return (root, BundleVerifier.Verify(root, new VerifyOptions(PinnedSigningKey: _signer.PublicKey), Ct));
    }

    [Fact]
    public async Task The_export_is_a_signed_bundle_that_the_offline_verifier_accepts_with_the_pinned_identity_key()
    {
        var (root, report) = await ExportAndVerifyAsync();

        Assert.True(report.Verified, string.Join("; ", report.Problems.Select(p => p.Code)));
        Assert.Equal("pinned", report.SigningKeySource);
        Assert.True(File.Exists(Path.Combine(root, "manifest.json")));
        Assert.Equal(_signer.PublicKey, await File.ReadAllBytesAsync(Path.Combine(root, "manifest.pub"), Ct));
        Assert.Equal(1, _signer.Signed);
        Assert.DoesNotContain(Directory.EnumerateDirectories(_dir.Path), d => Path.GetFileName(d).StartsWith('.'));
    }

    [Fact]
    public async Task The_manifest_names_the_configured_instance_id()
    {
        var (root, report) = await ExportAndVerifyAsync();

        Assert.Equal("inst-1", report.InstanceId);
        Assert.Contains("\"instanceId\":\"inst-1\"", await File.ReadAllTextAsync(Path.Combine(root, "manifest.json"), Ct), StringComparison.Ordinal);
        Assert.Contains("bazaar-export-inst-1-", Path.GetFileName(root), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("personal/__SUBJECT__.enc.jsonl")]
    [InlineData("manifest.json")]
    public async Task Changing_one_byte_of_the_bundle_fails_verification(string file)
    {
        var (root, _) = await ExportAndVerifyAsync();
        var path = Path.Combine(root, file.Replace("__SUBJECT__", Subject(_person)));
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes[bytes.Length / 2] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes, Ct);

        var report = BundleVerifier.Verify(root, new VerifyOptions(PinnedSigningKey: _signer.PublicKey), Ct);

        Assert.False(report.Verified);
    }

    [Fact]
    public async Task A_bundle_re_signed_with_another_key_fails_against_the_pinned_identity_key()
    {
        var (root, _) = await ExportAndVerifyAsync();
        var manifest = await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"), Ct);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (signature, publicKey) = BundleSigner.SignManifest(manifest, other);
        await File.WriteAllBytesAsync(Path.Combine(root, "manifest.sig"), signature, Ct);
        await File.WriteAllBytesAsync(Path.Combine(root, "manifest.pub"), publicKey, Ct);

        Assert.True(BundleVerifier.Verify(root, null, Ct).Verified);
        Assert.False(BundleVerifier.Verify(root, new VerifyOptions(PinnedSigningKey: _signer.PublicKey), Ct).Verified);
    }

    [Fact]
    public async Task Without_a_signer_it_refuses_before_reading_any_personal_data_and_writes_nothing()
    {
        Seed();
        using var sp = Build(withSigner: false);

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonSigningNotConfigured, result.RefusalReason);
        Assert.Equal("export_signing_not_configured", result.RefusalReason);
        Assert.Empty(_source.ReadFor);
        Assert.Empty(_audit.Entries);
        Assert.False(Directory.Exists(_dir.Path));
    }

    [Fact]
    public async Task A_signer_that_is_unavailable_refuses_the_same_way()
    {
        Seed();
        _signer.Available = false;
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonSigningNotConfigured, result.RefusalReason);
        Assert.Empty(_source.ReadFor);
    }

    [Fact]
    public async Task A_signer_that_fails_at_signing_time_leaves_no_bundle_and_no_staging()
    {
        Seed();
        _signer.FailSigning = true;
        using var sp = Build();

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonSigningNotConfigured, result.RefusalReason);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir.Path));
    }

    [Fact]
    public async Task Without_an_override_the_generated_instance_id_names_the_manifest()
    {
        Seed();
        using var sp = Build(withInstance: false, instanceSource: new FixedInstanceId("0197f0a0-0000-7000-8000-000000000001"));

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.True(result.Succeeded);
        Assert.Contains("0197f0a0-0000-7000-8000-000000000001", Directory.EnumerateDirectories(_dir.Path).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_override_setting_wins_over_the_generated_instance_id()
    {
        Seed();
        using var sp = Build(instanceSource: new FixedInstanceId("generated-id"));

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.True(result.Succeeded);
        var dir = Path.GetFileName(Directory.EnumerateDirectories(_dir.Path).Single());
        Assert.Contains("inst-1", dir, StringComparison.Ordinal);
        Assert.DoesNotContain("generated-id", dir, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_override_and_no_generated_id_yet_it_refuses_and_reads_nothing()
    {
        Seed();
        using var sp = Build(withInstance: false, instanceSource: new FixedInstanceId(null));

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonInstanceNotConfigured, result.RefusalReason);
        Assert.Empty(_source.ReadFor);
    }

    [Fact]
    public async Task An_unreadable_generated_id_refuses_the_export()
    {
        Seed();
        using var sp = Build(withInstance: false, instanceSource: new ThrowingInstanceId());

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonInstanceNotConfigured, result.RefusalReason);
        Assert.Empty(_source.ReadFor);
    }

    [Fact]
    public async Task Without_an_instance_id_it_refuses_before_reading_any_personal_data()
    {
        Seed();
        using var sp = Build(withInstance: false);

        var result = await sp.GetRequiredService<IDataSubjectExporter>().ExportAsync(_person, "owner", Ct);

        Assert.Equal(PersonalDataSubjectExporter.ReasonInstanceNotConfigured, result.RefusalReason);
        Assert.Empty(_source.ReadFor);
    }
}

/// <summary>A real ECDSA P-256 manifest signer standing in for the Identity-held export key.</summary>
internal sealed class EcdsaManifestSigner : IBundleManifestSigner, IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public bool Available { get; set; } = true;

    public bool FailSigning { get; set; }

    public int Signed { get; private set; }

    public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

    public ValueTask<bool> IsAvailableAsync(CancellationToken ct) => ValueTask.FromResult(Available);

    public ValueTask<ManifestSignatureResult> SignManifestAsync(ReadOnlyMemory<byte> manifest, CancellationToken ct)
    {
        if (FailSigning)
            return ValueTask.FromResult(ManifestSignatureResult.Failed("signing_key_refused"));
        Signed++;
        var (signature, publicKey) = BundleSigner.SignManifest(manifest.Span, _key);
        return ValueTask.FromResult(ManifestSignatureResult.Success(signature, publicKey));
    }

    public void Dispose() => _key.Dispose();
}

/// <summary>An instance id source with a fixed answer.</summary>
internal sealed class FixedInstanceId(string? id) : IInstanceIdSource
{
    public Task<string?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
}

/// <summary>An instance id source whose store cannot be reached.</summary>
internal sealed class ThrowingInstanceId : IInstanceIdSource
{
    public Task<string?> GetAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("database unavailable");
}
