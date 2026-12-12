namespace Bazaar.Server.TeamChat.Tests;

public sealed class GcPingerBuildTests
{
    [Fact]
    public void A_mention_of_a_member_with_a_handle_becomes_an_at_token_with_a_span_at_its_offset()
    {
        var vera = Guid.NewGuid();
        var (text, spans, skipped) = GcPinger.Build(
            [PingPart.Text("Hi "), PingPart.Mention(vera, "Vera"), PingPart.Text(", please look.")],
            new Dictionary<Guid, string> { [vera] = "vera" });

        Assert.Equal("Hi @vera, please look.", text);
        var span = Assert.Single(spans);
        Assert.Equal(3, span.Start);
        Assert.Equal(5, span.Length);
        Assert.Equal(vera, span.PrincipalId);
        Assert.Equal("@vera", text.Substring(span.Start, span.Length));
        Assert.Empty(skipped);
    }

    [Fact]
    public void A_principal_that_is_not_a_member_is_plain_text_and_reported_skipped()
    {
        var stranger = Guid.NewGuid();
        var (text, spans, skipped) = GcPinger.Build([PingPart.Mention(stranger, "Sam"), PingPart.Text(" is away.")], new Dictionary<Guid, string>());

        Assert.Equal("Sam is away.", text);
        Assert.Empty(spans);
        Assert.Equal([stranger], skipped);
    }

    [Fact]
    public void Two_mentions_get_two_spans_in_text_order()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var (text, spans, _) = GcPinger.Build(
            [PingPart.Mention(a, "A"), PingPart.Text(" and "), PingPart.Mention(b, "B")],
            new Dictionary<Guid, string> { [a] = "ann", [b] = "bo" });

        Assert.Equal("@ann and @bo", text);
        Assert.Equal([0, 9], spans.Select(s => s.Start));
    }
}
