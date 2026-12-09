using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Calendar.Postgres;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Postgres;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Interrupts.Postgres;
using Bazaar.Server.Mirror;
using Bazaar.Server.Mirror.Postgres;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Portability.Personal.Tests;

/// <summary>
/// Each owning module's contributor against real PostgreSQL: rows sealed through the owner's own codec are read back and opened,
/// an erased person key gives no envelopes, and another person's rows are never returned. Skipped on Windows without a test PostgreSQL.
/// </summary>
public sealed class PersonalFieldContributorTests(ContributorDb db) : IClassFixture<ContributorDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void RequirePg() => Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    // ---- calendar ----

    private Task AddEventAsync(Guid id, PersonalEnvelope sealedTitle) =>
        db.ExecAsync(
            "INSERT INTO calendar_event (id, kind, title_key_id, title_ct, title_nonce, starts_at, ends_at, tz, affects_availability, status) "
            + "VALUES ($1, 'planning', $2, $3, $4, $5, $6, 'UTC', false, 'proposed')",
            id, Guid.Parse(sealedTitle.KeyId), sealedTitle.Ciphertext, sealedTitle.Nonce,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Calendar_titles_are_read_by_key_owner_and_open_through_the_body_codec()
    {
        RequirePg();
        var codec = new FakeCodec();
        var (alice, bob) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (aliceKey, bobKey) = (codec.NewKey(), codec.NewKey());
        await db.AddKeyAsync(aliceKey, alice);
        await db.AddKeyAsync(bobKey, bob);
        var (e1, e2) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AddEventAsync(e1, codec.Seal("x", aliceKey, "Alice's dentist"));
        await AddEventAsync(e2, codec.Seal("x", bobKey, "Bob's secret"));
        var contributor = new CalendarPersonalFieldContributor(db.DataSource, codec);

        var envelopes = await contributor.ReadEnvelopesAsync(alice, Ct);

        var envelope = Assert.Single(envelopes);
        Assert.Equal($"calendar.title.{e1:N}", envelope.Field);
        Assert.Equal(aliceKey, envelope.KeyId);
        Assert.True(contributor.Owns(envelope.Field));
        Assert.Equal("Alice's dentist", await contributor.DecryptAsync(alice, envelope, Ct));
        Assert.DoesNotContain(envelopes, e => e.Field.Contains(e2.ToString("N"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Calendar_titles_of_an_erased_person_are_not_returned()
    {
        RequirePg();
        var codec = new FakeCodec();
        var person = Guid.CreateVersion7();
        var key = codec.NewKey();
        await db.AddKeyAsync(key, person, destroyed: true);
        await AddEventAsync(Guid.CreateVersion7(), codec.Seal("x", key, "gone"));

        Assert.Empty(await new CalendarPersonalFieldContributor(db.DataSource, codec).ReadEnvelopesAsync(person, Ct));
    }

    // ---- interrupts ----

    private Task AddFrameAsync(Guid id, PersonalEnvelope sealedReason) =>
        db.ExecAsync(
            "INSERT INTO interrupt_frame (id, agent_id, source, reason_sealed, reason_nonce, reason_key_id, gc_id, state, pushed_at) "
            + "VALUES ($1, $2, 'owner', $3, $4, $5, $6, 'done', now())",
            id, Guid.CreateVersion7(), sealedReason.Ciphertext, sealedReason.Nonce, Guid.Parse(sealedReason.KeyId), Guid.CreateVersion7());

    [Fact]
    public async Task Interrupt_reasons_are_read_by_key_owner_and_open_through_the_reason_cipher()
    {
        RequirePg();
        var codec = new FakeCodec();
        var (alice, bob) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (aliceKey, bobKey) = (codec.NewKey(), codec.NewKey());
        await db.AddKeyAsync(aliceKey, alice);
        await db.AddKeyAsync(bobKey, bob);
        var (f1, f2) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AddFrameAsync(f1, codec.Seal("x", aliceKey, "pager went off"));
        await AddFrameAsync(f2, codec.Seal("x", bobKey, "not alice"));
        var contributor = new InterruptPersonalFieldContributor(db.DataSource, new GcBodyInterruptReasonCipher(codec));

        var envelopes = await contributor.ReadEnvelopesAsync(alice, Ct);

        var envelope = Assert.Single(envelopes);
        Assert.Equal($"interrupt.reason.{f1:N}", envelope.Field);
        Assert.Equal("pager went off", await contributor.DecryptAsync(alice, envelope, Ct));
    }

    [Fact]
    public async Task Interrupt_reasons_of_an_erased_person_are_not_returned()
    {
        RequirePg();
        var codec = new FakeCodec();
        var person = Guid.CreateVersion7();
        var key = codec.NewKey();
        await db.AddKeyAsync(key, person, destroyed: true);
        await AddFrameAsync(Guid.CreateVersion7(), codec.Seal("x", key, "gone"));

        Assert.Empty(await new InterruptPersonalFieldContributor(db.DataSource, new GcBodyInterruptReasonCipher(codec)).ReadEnvelopesAsync(person, Ct));
    }

    // ---- mirror ----

    private static MirrorSignal Signal(string payload) =>
        new(Guid.CreateVersion7(), MirrorSignalKind.CardRejected, "tone:chatty", MirrorDirection.Avoid, "card-1", 1, payload, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Mirror_signals_and_profiles_are_read_by_key_owner_and_open_with_their_row_binding()
    {
        RequirePg();
        var (owner, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (ownerKey, otherKey) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var ownerCipher = new AesGcmMirrorCipher(ownerKey, RandomNumberGenerator.GetBytes(32));
        var otherCipher = new AesGcmMirrorCipher(otherKey, RandomNumberGenerator.GetBytes(32));
        await db.AddKeyAsync(ownerKey, owner);
        await db.AddKeyAsync(otherKey, other);
        var mine = Signal("I dislike long answers");
        await new PostgresMirrorStore(db.DataSource, ownerCipher).AddSignalAsync(mine, Ct);
        await new PostgresMirrorStore(db.DataSource, ownerCipher).AddProfileAsync(
            new MirrorProfile(41, [new MirrorRule("tone:chatty", MirrorDirection.Avoid, 1, ["card-1"])], DateTimeOffset.UtcNow), Ct);
        await new PostgresMirrorStore(db.DataSource, otherCipher).AddSignalAsync(Signal("someone else"), Ct);
        var contributor = new MirrorPersonalFieldContributor(db.DataSource, ownerCipher);

        var envelopes = await contributor.ReadEnvelopesAsync(owner, Ct);

        Assert.Equal(2, envelopes.Count);
        var signal = envelopes.Single(e => e.Field == $"mirror.signal.{mine.Id:N}");
        var profile = envelopes.Single(e => e.Field == "mirror.profile.41");
        Assert.All(envelopes, e => Assert.True(contributor.Owns(e.Field)));
        Assert.Equal("I dislike long answers", await contributor.DecryptAsync(owner, signal, Ct));
        Assert.Contains("tone:chatty", await contributor.DecryptAsync(owner, profile, Ct), StringComparison.Ordinal);
        // The associated data binds a value to its row: a swapped field name does not open.
        await Assert.ThrowsAnyAsync<CryptographicException>(async () =>
            await contributor.DecryptAsync(owner, signal with { Field = "mirror.profile.41" }, Ct));
    }

    [Fact]
    public async Task Mirror_rows_of_an_erased_person_are_not_returned()
    {
        RequirePg();
        var owner = Guid.CreateVersion7();
        var key = Guid.CreateVersion7();
        var cipher = new AesGcmMirrorCipher(key, RandomNumberGenerator.GetBytes(32));
        await db.AddKeyAsync(key, owner, destroyed: true);
        await new PostgresMirrorStore(db.DataSource, cipher).AddSignalAsync(Signal("gone"), Ct);

        Assert.Empty(await new MirrorPersonalFieldContributor(db.DataSource, cipher).ReadEnvelopesAsync(owner, Ct));
    }

    // ---- council ----

    private async Task<(Guid Vote, Guid Gc)> AddVoteAsync()
    {
        var gc = Guid.CreateVersion7();
        var vote = Guid.CreateVersion7();
        await db.ExecAsync("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'council', $1)", gc);
        await db.ExecAsync(
            "INSERT INTO council_vote (vote_id, gc_id, subject_ref, kind, motion_class, state, deadline_at, proposer_id, reveal_seed) "
            + "VALUES ($1, $2, 's', 'approve_reject', 'ordinary', 'collecting', now(), 'p', 1)",
            vote, gc);
        return (vote, gc);
    }

    private Task AddBallotAsync(Guid vote, string voter, ReasoningCiphertext reasoning) =>
        db.ExecAsync(
            "INSERT INTO council_ballot (vote_id, voter_id, phase, choice, reasoning_key_id, reasoning_ct, reasoning_nonce, submitted_at) "
            + "VALUES ($1, $2, 'independent', 'approve', $3, $4, $5, now())",
            vote, voter, reasoning.KeyId, reasoning.Ciphertext, reasoning.Nonce);

    [Fact]
    public async Task Council_ballots_versions_and_sealed_event_payloads_are_read_and_opened()
    {
        RequirePg();
        var cipher = new TestCouncilCipher();
        var (alice, bob) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (aliceSeal, bobSeal) = (cipher.Seal("alice reasoning"), cipher.Seal("bob reasoning"));
        await db.AddKeyAsync(aliceSeal.KeyId, alice);
        await db.AddKeyAsync(bobSeal.KeyId, bob);
        var (vote, gc) = await AddVoteAsync();
        await AddBallotAsync(vote, alice.ToString("D"), aliceSeal);
        await AddBallotAsync(vote, bob.ToString("D"), bobSeal);
        await db.ExecAsync(
            "INSERT INTO council_ballot_ver (vote_id, voter_id, phase, seq, choice, reasoning_key_id, reasoning_ct, reasoning_nonce, at) "
            + "VALUES ($1, $2, 'independent', 1, 'approve', $3, $4, $5, now())",
            vote, alice.ToString("D"), aliceSeal.KeyId, aliceSeal.Ciphertext, aliceSeal.Nonce);
        await db.ExecAsync("UPDATE gc SET head_seq = 1 WHERE gc_id = $1", gc);
        await db.ExecAsync(
            "INSERT INTO gc_event (gc_id, seq, kind, author_kind, author_id, source_trust, payload, payload_ct, key_id) "
            + "VALUES ($1, 1, 'council.reason', 'system', $2, 'system', '{}'::jsonb, $3, $4)",
            gc, Guid.Empty, CouncilSealedBlob.Pack(aliceSeal), aliceSeal.KeyId);
        var contributor = new CouncilPersonalFieldContributor(db.DataSource, cipher);

        var envelopes = await contributor.ReadEnvelopesAsync(alice, Ct);

        Assert.Equal(
            new[] { $"council.ballot_reasoning.{vote:N}.independent", $"council.ballot_version_reasoning.{vote:N}.independent.1", $"gc.event_payload.{gc:N}.1" }
                .Order(StringComparer.Ordinal),
            envelopes.Select(e => e.Field).Order(StringComparer.Ordinal));
        Assert.All(envelopes, e => Assert.True(contributor.Owns(e.Field)));
        foreach (var e in envelopes)
            Assert.Equal("alice reasoning", await contributor.DecryptAsync(alice, e, Ct));
        Assert.DoesNotContain(envelopes, e => e.KeyId == bobSeal.KeyId);
    }

    [Fact]
    public async Task Council_rows_of_an_erased_person_are_not_returned()
    {
        RequirePg();
        var cipher = new TestCouncilCipher();
        var person = Guid.CreateVersion7();
        var sealedReasoning = cipher.Seal("gone");
        await db.AddKeyAsync(sealedReasoning.KeyId, person, destroyed: true);
        var (vote, _) = await AddVoteAsync();
        await AddBallotAsync(vote, person.ToString("D"), sealedReasoning);

        Assert.Empty(await new CouncilPersonalFieldContributor(db.DataSource, cipher).ReadEnvelopesAsync(person, Ct));
    }
}

/// <summary>A real AES-GCM <see cref="ICouncilReasoningCipher"/> over in-memory keys, laid out as the production cipher does (text then tag, key id as associated data).</summary>
internal sealed class TestCouncilCipher : ICouncilReasoningCipher
{
    private readonly Dictionary<Guid, byte[]> _keys = [];

    public ReasoningCiphertext Seal(string text)
    {
        var keyId = Guid.CreateVersion7();
        var key = RandomNumberGenerator.GetBytes(32);
        _keys[keyId] = key;
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(text);
        var ct = new byte[plain.Length + 16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, ct.AsSpan(0, plain.Length), ct.AsSpan(plain.Length), keyId.ToByteArray());
        return new ReasoningCiphertext(keyId, ct, nonce);
    }

    public ValueTask<ReasoningCiphertext> SealAsync(string voterId, string plaintext, CancellationToken ct) =>
        throw new InvalidOperationException("The export must never seal.");

    public ValueTask<string> OpenAsync(string voterId, ReasoningCiphertext sealedText, CancellationToken ct)
    {
        var key = _keys.GetValueOrDefault(sealedText.KeyId) ?? throw new CryptographicException("destroyed");
        var len = sealedText.Ciphertext.Length - 16;
        var plain = new byte[len];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(sealedText.Nonce, sealedText.Ciphertext.AsSpan(0, len), sealedText.Ciphertext.AsSpan(len), plain, sealedText.KeyId.ToByteArray());
        return ValueTask.FromResult(Encoding.UTF8.GetString(plain));
    }
}
