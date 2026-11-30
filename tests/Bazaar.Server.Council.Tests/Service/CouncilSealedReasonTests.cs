using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.Tests.Service;

public class CouncilSealedReasonTests
{
    private static readonly string[] _threeVoters = ["cal", "dot", "eve"];

    private static async Task<(CouncilHarness H, Guid Id, ICouncilService Service)> RevealedAsync()
    {
        var h = new CouncilHarness { Options = new CouncilOptions { ReasonOrder = ReasonOrder.Fixed } };
        h.AddThreeVoters();
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(), CancellationToken.None);
        foreach (var voter in _threeVoters)
        {
            await service.SubmitBallotAsync(id, voter, Ballots.Independent(voter, "yes"), CancellationToken.None);
        }

        return (h, id, service);
    }

    [Fact]
    public async Task Reveal_appends_one_sealed_reason_per_voter_in_reveal_order_with_no_plaintext()
    {
        var (h, id, _) = await RevealedAsync();

        var reasons = h.Events.OfKind("council.reason").ToList();
        Assert.Equal(_threeVoters.Select(v => $"reason:{id:D}:{v}:independent:reveal").ToArray(), reasons.Select(e => e.IdempotencyKey).ToArray());
        Assert.All(reasons, reason =>
        {
            Assert.NotNull(reason.SealedBlob);
            Assert.NotEqual(Guid.Empty, reason.SealedKeyId);
            Assert.DoesNotContain(Ballots.Reasoning, reason.PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain(Ballots.Reasoning, Encoding.UTF8.GetString(reason.SealedBlob!), StringComparison.Ordinal);
            using var doc = JsonDocument.Parse(reason.PayloadJson);
            Assert.Equal("reveal", doc.RootElement.GetProperty("context").GetString());
            Assert.Equal("independent", doc.RootElement.GetProperty("phase").GetString());
            Assert.False(doc.RootElement.GetProperty("erased_at_write").GetBoolean());
        });
        Assert.True(h.Events.Events.FindIndex(e => e.Kind == "council.reveal") < h.Events.Events.FindIndex(e => e.Kind == "council.reason"));
    }

    [Fact]
    public async Task Sealed_blob_is_the_stored_seal_repacked_and_opens_with_the_cipher()
    {
        var (h, id, _) = await RevealedAsync();
        var stored = (await h.Store.ListSealedReasonsAsync(id, CancellationToken.None)).Single(r => r.VoterId == "cal");
        var evt = h.Events.OfKind("council.reason").Single(e => e.IdempotencyKey.Contains(":cal:", StringComparison.Ordinal));

        Assert.Equal(stored.Reasoning.KeyId, evt.SealedKeyId);
        Assert.Equal(CouncilSealedBlob.Pack(stored.Reasoning), evt.SealedBlob);
        var unpacked = CouncilSealedBlob.Unpack(evt.SealedBlob!, evt.SealedKeyId!.Value);
        Assert.Equal(stored.Reasoning.Ciphertext, unpacked.Ciphertext);
        Assert.Equal(stored.Reasoning.Nonce, unpacked.Nonce);
    }

    [Fact]
    public async Task Decision_payload_carries_no_reasoning_and_follow_up_reasons_are_sealed_rows()
    {
        var h = new CouncilHarness();
        h.AddThreeVoters();
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(highImpact: true), CancellationToken.None);
        await service.SubmitBallotAsync(id, "cal", Ballots.Independent("cal", "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(id, "dot", Ballots.Independent("dot", "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(id, "eve", Ballots.Independent("eve", "no"), CancellationToken.None);
        foreach (var voter in _threeVoters)
        {
            await service.SubmitBallotAsync(id, voter, Ballots.FollowUp(voter, "yes"), CancellationToken.None);
        }

        var decision = h.Events.OfKind("council.decision").Single();
        Assert.DoesNotContain(Ballots.Reasoning, decision.PayloadJson, StringComparison.Ordinal);
        var followUps = h.Events.OfKind("council.reason").Where(e => e.IdempotencyKey.EndsWith(":follow_up:decision", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, followUps.Count);
        Assert.Equal(3, h.Events.OfKind("council.reason").Count(e => e.IdempotencyKey.EndsWith(":independent:reveal", StringComparison.Ordinal)));
    }

    [Fact]
    public void Blob_round_trips_and_rejects_a_bad_format_byte_or_short_input()
    {
        var keyId = Guid.CreateVersion7();
        var source = new ReasoningCiphertext(keyId, RandomNumberGenerator.GetBytes(40), RandomNumberGenerator.GetBytes(12));

        var blob = CouncilSealedBlob.Pack(source);
        var back = CouncilSealedBlob.Unpack(blob, keyId);
        Assert.Equal(source.Ciphertext, back.Ciphertext);
        Assert.Equal(source.Nonce, back.Nonce);

        blob[0] = 9;
        Assert.Throws<CryptographicException>(() => CouncilSealedBlob.Unpack(blob, keyId));
        Assert.Throws<CryptographicException>(() => CouncilSealedBlob.Unpack(new byte[5], keyId));
        Assert.Throws<CryptographicException>(() => CouncilSealedBlob.Pack(new ReasoningCiphertext(keyId, [1], new byte[11])));
    }

    private const string _ownerText = "The owner sides with beta because it is simpler.";

    private static async Task<(CouncilHarness H, Guid Id)> EscalatedThenResolvedAsync(string? reasoning)
    {
        var h = new CouncilHarness();
        h.AddThreeVoters();
        string[] options = ["alpha", "beta", "gamma"];
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(VoteKind.OptionChoice, options: options), CancellationToken.None);
        string[] choices = ["alpha", "beta", "gamma"];
        for (var round = 0; round < 2; round++)
        {
            for (var v = 0; v < _threeVoters.Length; v++)
            {
                var ballot = round == 0 ? Ballots.Independent(_threeVoters[v], choices[v]) : Ballots.FollowUp(_threeVoters[v], choices[v]);
                await service.SubmitBallotAsync(id, _threeVoters[v], ballot, CancellationToken.None);
            }
        }

        await service.ResolveEscalationAsync(id, CouncilHarness.OwnerId, "beta", reasoning, CancellationToken.None);
        return (h, id);
    }

    [Fact]
    public async Task Owner_reasoning_is_sealed_under_the_owners_key_and_never_in_the_clear()
    {
        var (h, id) = await EscalatedThenResolvedAsync(_ownerText);

        var ownerRow = h.Events.OfKind("council.reason").Single(e => e.IdempotencyKey.EndsWith(":owner_resolution:owner_resolution", StringComparison.Ordinal));
        var ownerId = CouncilHarness.OwnerId.ToString("D");
        Assert.Equal($"reason:{id:D}:{ownerId}:owner_resolution:owner_resolution", ownerRow.IdempotencyKey);
        Assert.NotNull(ownerRow.SealedBlob);
        Assert.NotEqual(Guid.Empty, ownerRow.SealedKeyId);
        using var doc = JsonDocument.Parse(ownerRow.PayloadJson);
        Assert.Equal("owner_resolution", doc.RootElement.GetProperty("context").GetString());
        Assert.Equal(ownerId, doc.RootElement.GetProperty("voter_id").GetString());

        // No event of any kind carries the text, in the payload or in the sealed bytes.
        foreach (var evt in h.Events.Events)
        {
            Assert.DoesNotContain(_ownerText, evt.PayloadJson, StringComparison.Ordinal);
            if (evt.SealedBlob is { } blob)
                Assert.DoesNotContain(_ownerText, Encoding.UTF8.GetString(blob), StringComparison.Ordinal);
        }

        var decision = h.Events.OfKind("council.decision").Single();
        Assert.Contains("\"has_owner_reasoning\":true", decision.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Owner_reasoning_opens_with_the_owners_key_and_is_unreadable_after_the_key_is_destroyed()
    {
        var (h, _) = await EscalatedThenResolvedAsync(_ownerText);
        var ownerRow = h.Events.OfKind("council.reason").Single(e => e.IdempotencyKey.EndsWith(":owner_resolution:owner_resolution", StringComparison.Ordinal));
        var sealedText = CouncilSealedBlob.Unpack(ownerRow.SealedBlob!, ownerRow.SealedKeyId!.Value);
        var ownerId = CouncilHarness.OwnerId.ToString("D");

        Assert.Equal(_ownerText, await h.Store.Cipher.OpenAsync(ownerId, sealedText, CancellationToken.None));

        h.Store.Cipher.Destroy(ownerId);

        await Assert.ThrowsAsync<CryptographicException>(async () => await h.Store.Cipher.OpenAsync(ownerId, sealedText, CancellationToken.None));
        // Erasure keeps structure: the decision event and its choice are still there.
        Assert.Contains("\"choice\":\"beta\"", h.Events.OfKind("council.decision").Single().PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolution_without_reasoning_writes_no_owner_row()
    {
        var (h, _) = await EscalatedThenResolvedAsync(null);

        Assert.DoesNotContain(h.Events.OfKind("council.reason"), e => e.IdempotencyKey.EndsWith(":owner_resolution:owner_resolution", StringComparison.Ordinal));
        Assert.Contains("\"has_owner_reasoning\":false", h.Events.OfKind("council.decision").Single().PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Owner_reasoning_is_refused_before_any_state_change_when_no_cipher_is_registered()
    {
        var h = new CouncilHarness();
        h.AddThreeVoters();
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(VoteKind.OptionChoice, options: ["alpha", "beta", "gamma"]), CancellationToken.None);
        string[] choices = ["alpha", "beta", "gamma"];
        for (var round = 0; round < 2; round++)
        {
            for (var v = 0; v < _threeVoters.Length; v++)
            {
                await service.SubmitBallotAsync(id, _threeVoters[v], round == 0 ? Ballots.Independent(_threeVoters[v], choices[v]) : Ballots.FollowUp(_threeVoters[v], choices[v]), CancellationToken.None);
            }
        }

        var noCipher = new CouncilService(h.Store, h.Events, h.Membership, h.Options, h.Clock, h.Writer);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noCipher.ResolveEscalationAsync(id, CouncilHarness.OwnerId, "beta", _ownerText, CancellationToken.None));
        Assert.Empty(h.Events.OfKind("council.decision"));
    }
}
