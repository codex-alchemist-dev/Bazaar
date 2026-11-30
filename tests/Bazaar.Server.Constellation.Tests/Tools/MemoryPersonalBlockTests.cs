using System.Security.Cryptography;
using Bazaar.Contracts.Memory;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Personal;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Vault.Access;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Memory.Tools;

/// <summary>Per-subject encrypted personal blocks in memory notes (docs/design/08-memory-system.md section 9, C01).</summary>
public class MemoryPersonalBlockTests
{
    private const string _agent = "alpha";
    private const string _canary = "Dana Okafor lives at 14 Harbour Lane and prefers calls after 6pm";
    private static readonly Guid _subject = Guid.Parse("0a0a0a0a-0000-4000-8000-000000000042");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeKeys : IMemoryPersonKeys
    {
        private readonly Dictionary<Guid, (Guid KeyId, byte[] Key)> _active = [];
        private readonly Dictionary<Guid, byte[]> _byId = [];

        public ValueTask<(Guid KeyId, byte[] Key)> GetOrCreateActiveAsync(Guid subject, CancellationToken cancellationToken)
        {
            if (!_active.TryGetValue(subject, out var entry))
            {
                entry = (Guid.CreateVersion7(), RandomNumberGenerator.GetBytes(32));
                _active[subject] = entry;
                _byId[entry.KeyId] = entry.Key;
            }

            return ValueTask.FromResult((entry.KeyId, (byte[])entry.Key.Clone()));
        }

        public ValueTask<byte[]?> GetAsync(Guid keyId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_byId.TryGetValue(keyId, out var key) ? (byte[]?)key.Clone() : null);

        /// <summary>Erasure: destroys every key of the subject.</summary>
        public void Destroy(Guid subject)
        {
            if (_active.TryGetValue(subject, out var entry))
                _byId.Remove(entry.KeyId);
        }
    }

    private sealed class Harness : IDisposable
    {
        public FakeKeys Keys { get; } = new();
        public InMemoryMemoryVault Vault { get; } = new();
        public MemoryWriteQueueRegistry Queues { get; }
        public MemoryToolService Service { get; }
        public AesGcmMemoryPersonalCipher Cipher { get; }

        public Harness(bool withCipher = true)
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
            Cipher = new AesGcmMemoryPersonalCipher(Keys);
            Queues = new MemoryWriteQueueRegistry(Vault, new InMemoryMemorySpool(), time);
            var membership = new StaticProjectMembership(new Dictionary<string, ProjectMembers>());
            Service = new MemoryToolService(Vault, Queues, new VaultPathAccess(membership), new InMemoryMemoryAccessLog(), time, null, withCipher ? Cipher : null);
        }

        public void Dispose()
        {
            Service.Dispose();
            Queues.Dispose();
        }
    }

    private static MemoryStoreRequest Request(string body) =>
        new(_agent, "private", "procedural", "Call preference", body, "agent", "turn-1", null);

    private static string TaggedBody() => $"Met the contact today. <personal subject=\"{_subject:D}\">{_canary}</personal> Follow up next week.";

    private static async Task<(string NoteId, string Path)> StoreAsync(Harness h, string body)
    {
        var stored = await h.Service.StoreAsync(VaultPrincipal.Agent(_agent), Request(body), ct: Ct);
        Assert.True(stored.IsSuccess, stored.Error?.Message);
        await h.Service.FlushTurnAsync(_agent, Ct);
        return (stored.Value!.NoteId, stored.Value.Path);
    }

    [Fact]
    public async Task A_tagged_span_is_stored_encrypted_and_the_canary_is_in_no_file()
    {
        using var h = new Harness();

        var (noteId, path) = await StoreAsync(h, TaggedBody());

        var text = h.Vault.Files[path];
        Assert.DoesNotContain(_canary, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Harbour", text, StringComparison.Ordinal);
        Assert.Contains("```bazaar-personal", text, StringComparison.Ordinal);
        Assert.Contains($"subject: {_subject:D}", text, StringComparison.Ordinal);
        Assert.Contains("Follow up next week.", text, StringComparison.Ordinal);
        Assert.Contains(_subject.ToString("D"), NoteDocument.Parse(text).Document!.Note.Subjects);
        Assert.NotEmpty(noteId);
    }

    [Fact]
    public async Task Reads_show_the_placeholder_not_the_plaintext_or_the_ciphertext()
    {
        using var h = new Harness();
        await StoreAsync(h, TaggedBody());

        var retrieved = await h.Service.RetrieveAsync(
            VaultPrincipal.Agent(_agent),
            new MemoryRetrieveRequest(_agent, "contact today", "private", null, 500, 5),
            Ct);

        var hit = Assert.Single(retrieved.Value!.Hits);
        Assert.Contains(PersonalBlockCodec.Placeholder, hit.BodyExcerpt, StringComparison.Ordinal);
        Assert.DoesNotContain(_canary, hit.BodyExcerpt, StringComparison.Ordinal);
        Assert.DoesNotContain("bazaar-personal", hit.BodyExcerpt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_path_reveals_the_plaintext_and_erasure_by_key_destruction_makes_it_unreadable()
    {
        using var h = new Harness();
        var (noteId, path) = await StoreAsync(h, TaggedBody());
        var body = NoteDocument.Parse(h.Vault.Files[path]).Document!.Body;

        var revealed = await PersonalBlockCodec.RevealAsync(body, noteId, h.Cipher, Ct);
        Assert.Contains(_canary, revealed, StringComparison.Ordinal);

        h.Keys.Destroy(_subject);

        var after = await PersonalBlockCodec.RevealAsync(body, noteId, h.Cipher, Ct);
        Assert.DoesNotContain(_canary, after, StringComparison.Ordinal);
        Assert.Contains(PersonalBlockCodec.ErasedPlaceholder, after, StringComparison.Ordinal);
        Assert.Contains("Follow up next week.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_block_moved_to_another_note_does_not_open()
    {
        using var h = new Harness();
        var (noteId, path) = await StoreAsync(h, TaggedBody());
        var block = Assert.Single(PersonalBlockCodec.Find(NoteDocument.Parse(h.Vault.Files[path]).Document!.Body));

        await Assert.ThrowsAsync<AuthenticationTagMismatchException>(async () => await h.Cipher.OpenAsync(block, "another-note-id", Ct));
        Assert.Equal(_canary, await h.Cipher.OpenAsync(block, noteId, Ct));
    }

    [Fact]
    public async Task A_tag_with_no_cipher_is_refused_and_nothing_is_written()
    {
        using var h = new Harness(withCipher: false);

        var outcome = await h.Service.StoreAsync(VaultPrincipal.Agent(_agent), Request(TaggedBody()), ct: Ct);

        Assert.False(outcome.IsSuccess);
        await h.Service.FlushTurnAsync(_agent, Ct);
        Assert.Empty(h.Vault.Commits);
    }

    [Theory]
    [InlineData("Text <personal subject=\"not-a-guid\">x</personal>")]
    [InlineData("Text <personal subject=\"0a0a0a0a-0000-4000-8000-000000000042\">never closed")]
    [InlineData("Text <personal subject=\"0a0a0a0a-0000-4000-8000-000000000042\">a <personal subject=\"0a0a0a0a-0000-4000-8000-000000000042\">b</personal></personal>")]
    [InlineData("Text <personal subject=\"0a0a0a0a-0000-4000-8000-000000000042\"></personal>")]
    [InlineData("Text <personal subject=\"00000000-0000-0000-0000-000000000000\">x</personal>")]
    public async Task A_malformed_tag_is_refused_and_nothing_is_written(string body)
    {
        using var h = new Harness();

        var outcome = await h.Service.StoreAsync(VaultPrincipal.Agent(_agent), Request(body), ct: Ct);

        Assert.False(outcome.IsSuccess);
        await h.Service.FlushTurnAsync(_agent, Ct);
        Assert.Empty(h.Vault.Commits);
    }

    [Fact]
    public async Task An_update_that_writes_back_the_placeholder_is_refused()
    {
        using var h = new Harness();
        var (noteId, _) = await StoreAsync(h, TaggedBody());

        var outcome = await h.Service.UpdateAsync(
            VaultPrincipal.Agent(_agent),
            new MemoryUpdateRequest(_agent, noteId, 1, $"Met the contact. {PersonalBlockCodec.Placeholder}", null),
            Ct);

        Assert.False(outcome.IsSuccess);
    }

    [Fact]
    public async Task An_update_can_add_a_new_tagged_span_and_the_old_block_stays_sealed()
    {
        using var h = new Harness();
        var (noteId, path) = await StoreAsync(h, "Plain note about a contact.");
        Assert.DoesNotContain("bazaar-personal", h.Vault.Files[path], StringComparison.Ordinal);

        var outcome = await h.Service.UpdateAsync(
            VaultPrincipal.Agent(_agent),
            new MemoryUpdateRequest(_agent, noteId, 1, TaggedBody(), null),
            Ct);
        Assert.True(outcome.IsSuccess, outcome.Error?.Message);
        await h.Service.FlushTurnAsync(_agent, Ct);

        var text = h.Vault.Files.Values.Last(t => t.Contains("bazaar-personal", StringComparison.Ordinal));
        Assert.DoesNotContain(_canary, text, StringComparison.Ordinal);
    }
}
