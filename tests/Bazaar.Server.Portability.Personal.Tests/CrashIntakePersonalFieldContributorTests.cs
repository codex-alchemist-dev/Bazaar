using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Diagnostics;
using Bazaar.Server.Diagnostics.Adapters;
using Bazaar.Server.Diagnostics.Postgres;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Portability.Personal.Tests;

/// <summary>
/// The crash intake contributor against real PostgreSQL, with rows sealed by the real <see cref="PersonKeyCrashSealer"/>: a sealed report
/// and screenshot are read back and opened, a destroyed key gives nothing, other people's rows are excluded, and field names carry ids only.
/// Skipped on Windows without a test PostgreSQL.
/// </summary>
public sealed class CrashIntakePersonalFieldContributorTests(ContributorDb db) : IClassFixture<ContributorDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void RequirePg() => Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private sealed class Keys(ContributorDb db) : ICrashKeyStore
    {
        private readonly Dictionary<Guid, byte[]> _data = [];
        private readonly Dictionary<Guid, Guid> _active = [];

        public async ValueTask<CrashDataKey> GetOrCreateActiveAsync(Guid ownerId, CancellationToken ct)
        {
            if (!_active.TryGetValue(ownerId, out var keyId))
            {
                keyId = Guid.CreateVersion7();
                _active[ownerId] = keyId;
                _data[keyId] = RandomNumberGenerator.GetBytes(32);
                await db.AddKeyAsync(keyId, ownerId);
            }

            return new CrashDataKey(keyId, (byte[])_data[keyId].Clone());
        }

        public ValueTask<byte[]?> UnwrapAsync(Guid keyId, CancellationToken ct) =>
            ValueTask.FromResult(_data.TryGetValue(keyId, out var k) ? (byte[]?)k.Clone() : null);

        public Task DestroyAsync(Guid keyId) =>
            db.ExecAsync("UPDATE person_key SET wrapped_key = NULL, destroyed_at = now() WHERE key_id = $1", keyId);
    }

    private sealed class Installs(Dictionary<Guid, Guid> owners) : ICrashInstallDirectory
    {
        public Task<Guid?> GetOwnerAsync(Guid installId, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(owners.TryGetValue(installId, out var o) ? o : null);

        public Task<IReadOnlyList<Guid>> GetInstallsAsync(Guid personId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([.. owners.Where(p => p.Value == personId).Select(p => p.Key)]);
    }

    private async Task EnsureGroupAsync(string fingerprint) =>
        await db.ExecAsync(
            "INSERT INTO crash_group (fingerprint, version, status, occurrence_count, first_seen_version, last_seen_version, first_seen_at, last_seen_at, facts) "
            + "VALUES ($1, 1, 'Open', 1, '0.1.0', '0.1.0', now(), now(), '{}'::jsonb) ON CONFLICT DO NOTHING", fingerprint);

    private async Task AddReportAsync(PersonKeyCrashSealer sealer, Guid install, Guid reportId, string body)
    {
        var fp = "fp1:" + new string('a', 32);
        await EnsureGroupAsync(fp);
        var sealedBody = await sealer.SealAsync(install, SealedPayloadKind.Report, reportId, Encoding.UTF8.GetBytes(body), Ct);
        await db.ExecAsync(
            "INSERT INTO crash_report (report_id, install_id, fingerprint, created_at, received_at, client_version, symbols, body_sha256, key_id, nonce, ciphertext, tag) "
            + "VALUES ($1, $2, $3, now(), now(), '0.1.0', 'Missing', $4, $5, $6, $7, $8)",
            reportId, install, fp, new string('0', 64), sealedBody.KeyId, sealedBody.Nonce, sealedBody.Ciphertext, sealedBody.Tag);
    }

    private async Task AddAttachmentAsync(PersonKeyCrashSealer sealer, Guid install, Guid reportId, Guid attachmentId, byte[] data)
    {
        var sealedData = await sealer.SealAsync(install, SealedPayloadKind.Attachment, attachmentId, data, Ct);
        await db.ExecAsync(
            "INSERT INTO crash_attachment (attachment_id, report_id, content_type, sha256, key_id, nonce, ciphertext, tag) VALUES ($1, $2, 'image/png', $3, $4, $5, $6, $7)",
            attachmentId, reportId, new string('1', 64), sealedData.KeyId, sealedData.Nonce, sealedData.Ciphertext, sealedData.Tag);
    }

    [Fact]
    public async Task Sealed_report_and_screenshot_are_read_by_key_owner_and_opened_with_the_sealers_binding()
    {
        RequirePg();
        var (person, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (installMine, installOther) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var keys = new Keys(db);
        var sealer = new PersonKeyCrashSealer(keys, new Installs(new() { [installMine] = person, [installOther] = other }), CrashSealingOptions.Default);
        var (report, attachment, otherReport) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        await AddReportAsync(sealer, installMine, report, "{\"stack\":\"my crash\"}");
        await AddAttachmentAsync(sealer, installMine, report, attachment, png);
        await AddReportAsync(sealer, installOther, otherReport, "{\"stack\":\"someone else\"}");
        var contributor = new CrashIntakePersonalFieldContributor(db.DataSource, sealer);

        var envelopes = await contributor.ReadEnvelopesAsync(person, Ct);

        Assert.Equal(2, envelopes.Count);
        Assert.All(envelopes, e => Assert.True(contributor.Owns(e.Field)));
        var body = envelopes.Single(e => e.Field == $"crash.body.{report:N}");
        var data = envelopes.Single(e => e.Field == $"crash.data.{attachment:N}");
        Assert.Equal("{\"stack\":\"my crash\"}", await contributor.DecryptAsync(person, body, Ct));
        Assert.Equal(Convert.ToBase64String(png), await contributor.DecryptAsync(person, data, Ct));
        // The associated data binds a value to its kind and record: a swapped field name does not open.
        await Assert.ThrowsAnyAsync<CryptographicException>(async () =>
            await contributor.DecryptAsync(person, body with { Field = $"crash.data.{attachment:N}" }, Ct));
        // Another person's key never opens through this person's export.
        Assert.Null(await contributor.DecryptAsync(other, body, Ct));
    }

    [Fact]
    public async Task Rows_of_other_people_are_never_returned()
    {
        RequirePg();
        var (person, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var installOther = Guid.CreateVersion7();
        var sealer = new PersonKeyCrashSealer(new Keys(db), new Installs(new() { [installOther] = other }), CrashSealingOptions.Default);
        await AddReportAsync(sealer, installOther, Guid.CreateVersion7(), "{}");

        Assert.Empty(await new CrashIntakePersonalFieldContributor(db.DataSource, sealer).ReadEnvelopesAsync(person, Ct));
    }

    [Fact]
    public async Task A_destroyed_key_gives_no_envelopes_and_no_plaintext()
    {
        RequirePg();
        var person = Guid.CreateVersion7();
        var install = Guid.CreateVersion7();
        var keys = new Keys(db);
        var sealer = new PersonKeyCrashSealer(keys, new Installs(new() { [install] = person }), CrashSealingOptions.Default);
        var report = Guid.CreateVersion7();
        await AddReportAsync(sealer, install, report, "{\"stack\":\"gone\"}");
        var contributor = new CrashIntakePersonalFieldContributor(db.DataSource, sealer);
        var envelope = Assert.Single(await contributor.ReadEnvelopesAsync(person, Ct));

        await keys.DestroyAsync(envelope.KeyId);

        Assert.Empty(await contributor.ReadEnvelopesAsync(person, Ct));
        Assert.Null(await contributor.DecryptAsync(person, envelope, Ct));
    }

    [Fact]
    public async Task Company_key_rows_of_shared_devices_belong_to_no_person()
    {
        RequirePg();
        var person = Guid.CreateVersion7();
        var sharedInstall = Guid.CreateVersion7();
        var sealer = new PersonKeyCrashSealer(new Keys(db), new Installs([]), CrashSealingOptions.Default);
        await AddReportAsync(sealer, sharedInstall, Guid.CreateVersion7(), "{}");

        Assert.Empty(await new CrashIntakePersonalFieldContributor(db.DataSource, sealer).ReadEnvelopesAsync(person, Ct));
    }

    [Fact]
    public async Task Field_names_hold_ids_only_and_unknown_fields_are_not_owned()
    {
        RequirePg();
        var person = Guid.CreateVersion7();
        var install = Guid.CreateVersion7();
        var sealer = new PersonKeyCrashSealer(new Keys(db), new Installs(new() { [install] = person }), CrashSealingOptions.Default);
        var report = Guid.CreateVersion7();
        await AddReportAsync(sealer, install, report, "{\"stack\":\"secret text\"}");
        var contributor = new CrashIntakePersonalFieldContributor(db.DataSource, sealer);

        var envelope = Assert.Single(await contributor.ReadEnvelopesAsync(person, Ct));

        Assert.Matches("^crash\\.(body|data)\\.[0-9a-f]{32}$", envelope.Field);
        Assert.DoesNotContain("secret", envelope.Field, StringComparison.Ordinal);
        Assert.False(contributor.Owns("mirror.signal.x"));
        Assert.Null(await contributor.DecryptAsync(person, envelope with { Field = "crash.body.not-an-id" }, Ct));
    }
}
