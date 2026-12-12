using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Contracts.Tests.Wire;

/// <summary>Wire 1.1 (doc 02, "GC message badge fields"): four optional fields, old and new frames still parse.</summary>
public class GcMessageBadgeWireTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _author = Guid.Parse("0196a6f0-0000-7000-8000-000000000002");
    private static readonly DateTimeOffset _at = new(2026, 10, 25, 5, 36, 0, TimeSpan.Zero);

    private static WireGcMessage Plain() => new(_gc, 12, 40, _gc, _author, "hi", _at, false, [], null);

    private static Envelope Frame(ReadOnlyMemory<byte> payload) =>
        new(1, WireTypes.GcMessage, EnvelopeKind.Event, null, null, WireStreams.Gc(_gc), 12, _at, payload);

    private static readonly JsonSerializerOptions _legacyOptions = new(JsonSerializerDefaults.Web);

    private static string Json(WireGcMessage m) => Encoding.UTF8.GetString(_codec.EncodePayload(m).ToArray());

    [Fact]
    public void Protocol_minor_is_raised_for_the_additive_change()
    {
        Assert.Equal(1, WireProtocol.Major);
        Assert.True(WireProtocol.Minor >= 4, "the badge fields arrived with minor 1.1 and stay; later minors only add");
    }

    [Fact]
    public void Badge_fields_round_trip()
    {
        var sent = Plain() with { AuthorRole = "Charles, lead", AuthorModel = "Haiku 5.5", CostAmount = 0.0123m, CostUnit = "usd" };

        var back = _codec.DecodePayload<WireGcMessage>(Frame(_codec.EncodePayload(sent)));

        Assert.Equal("Charles, lead", back.AuthorRole);
        Assert.Equal("Haiku 5.5", back.AuthorModel);
        Assert.Equal(0.0123m, back.CostAmount);
        Assert.Equal("usd", back.CostUnit);
    }

    [Fact]
    public void Absent_badge_fields_are_not_written()
    {
        var json = Json(Plain());

        Assert.DoesNotContain("authorRole", json, StringComparison.Ordinal);
        Assert.DoesNotContain("authorModel", json, StringComparison.Ordinal);
        Assert.DoesNotContain("costAmount", json, StringComparison.Ordinal);
        Assert.DoesNotContain("costUnit", json, StringComparison.Ordinal);
    }

    [Fact]
    public void New_client_reads_an_old_frame_with_every_badge_field_null()
    {
        var old = $$"""{"gcId":"{{_gc}}","n":12,"ev":40,"messageId":"{{_gc}}","authorId":"{{_author}}","text":"hi","ts":"2026-10-25T05:36:00+00:00","edited":false,"mentions":[],"withdrawn":false}""";

        var msg = _codec.DecodePayload<WireGcMessage>(Frame(Encoding.UTF8.GetBytes(old)));

        Assert.Equal("hi", msg.Text);
        Assert.Null(msg.AuthorRole);
        Assert.Null(msg.AuthorModel);
        Assert.Null(msg.CostAmount);
        Assert.Null(msg.CostUnit);
    }

    [Fact]
    public void Old_client_reads_a_new_frame_and_ignores_the_added_fields()
    {
        var sent = Plain() with { AuthorRole = "owner", AuthorModel = "Sonnet 5.5", CostAmount = 1m, CostUnit = "usd" };

        // A 1.0 client knows only the original eleven fields; unknown fields must be skipped, not rejected.
        var seenByOldClient = JsonSerializer.Deserialize<LegacyGcMessage>(_codec.EncodePayload(sent).ToArray(), _legacyOptions);

        Assert.NotNull(seenByOldClient);
        Assert.Equal(12, seenByOldClient.N);
        Assert.Equal(40, seenByOldClient.Ev);
        Assert.Equal("hi", seenByOldClient.Text);
        Assert.Equal(_author, seenByOldClient.AuthorId);
    }

    [Fact]
    public void Original_fields_keep_their_names_so_a_new_frame_only_adds_keys()
    {
        var plain = JsonElement.Parse(Json(Plain())).EnumerateObject().Select(p => p.Name).ToHashSet();
        var badged = JsonElement.Parse(Json(Plain() with { AuthorRole = "x", AuthorModel = "y", CostAmount = 1m, CostUnit = "usd" }))
           .EnumerateObject().Select(p => p.Name).ToHashSet();

        Assert.True(plain.IsSubsetOf(badged));
        Assert.Equal(["authorModel", "authorRole", "costAmount", "costUnit"], badged.Except(plain).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The 1.0 shape of the payload, as an old client reads it.</summary>
    private sealed record LegacyGcMessage(Guid GcId, long N, long Ev, Guid MessageId, Guid AuthorId, string Text, DateTimeOffset Ts, bool Edited, Guid[] Mentions, long? ReplyToN, bool Withdrawn);
}
