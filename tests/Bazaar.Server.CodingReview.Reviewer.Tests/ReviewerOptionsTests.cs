using Bazaar.Server.CodingReview.Reviewer;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodingReview.Reviewer.Tests;

public sealed class ReviewerOptionsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => p.Value)).Build();

    [Fact]
    public void Nothing_set_gives_the_shipped_defaults()
    {
        var options = ReviewerOptions.From(Config());

        Assert.Null(options.AgentId);
        Assert.Equal("Reviewer", options.Role);
        Assert.Equal(1500, options.MaxOutputTokens);
        Assert.Equal(8000, options.MaxReplyChars);
        Assert.Empty(options.Families);
    }

    [Fact]
    public void A_blank_agent_id_means_none_and_a_guid_is_parsed()
    {
        var id = Guid.NewGuid();

        Assert.Null(ReviewerOptions.From(Config((ReviewerOptions.Section + ":AgentId", "   "))).AgentId);
        Assert.Equal(id, ReviewerOptions.From(Config((ReviewerOptions.Section + ":AgentId", id.ToString("D")))).AgentId);
    }

    [Fact]
    public void A_role_is_trimmed_and_a_blank_role_falls_back_to_reviewer()
    {
        Assert.Equal("Auditor", ReviewerOptions.From(Config((ReviewerOptions.Section + ":Role", "  Auditor  "))).Role);
        Assert.Equal("Reviewer", ReviewerOptions.From(Config((ReviewerOptions.Section + ":Role", "   "))).Role);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("12345")]
    public void A_bad_agent_id_stops_the_start_and_names_the_key(string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ReviewerOptions.From(Config((ReviewerOptions.Section + ":AgentId", value))));

        Assert.Contains("AgentId", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MaxOutputTokens", "0")]
    [InlineData("MaxOutputTokens", "-5")]
    [InlineData("MaxOutputTokens", "abc")]
    [InlineData("MaxOutputTokens", "1.5")]
    [InlineData("MaxReplyChars", "0")]
    [InlineData("MaxReplyChars", "+10")]
    public void A_limit_that_is_not_a_positive_whole_number_names_its_key(string name, string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ReviewerOptions.From(Config((ReviewerOptions.Section + ":" + name, value))));

        Assert.Contains(name, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Families_are_read_trimmed_and_blank_entries_are_ignored()
    {
        var options = ReviewerOptions.From(Config(
            ("Coding:Review:Families:gpt-x", "  openai  "),
            ("Coding:Review:Families:blank-one", "   ")));

        Assert.Equal("openai", options.Families["gpt-x"]);
        Assert.False(options.Families.ContainsKey("blank-one"));
    }

    [Theory]
    [InlineData("claude-haiku-5-5", "claude")]
    [InlineData("vendor/model-x", "vendor")]
    [InlineData("plain", "plain")]
    [InlineData("-leading", "-leading")]
    public void Without_a_configured_family_the_prefix_before_the_first_slash_or_dash_is_used(string model, string family)
    {
        Assert.Equal(family, ReviewerOptions.From(Config()).FamilyOf(model));
    }

    [Fact]
    public void A_configured_family_wins_over_the_prefix_rule()
    {
        var options = ReviewerOptions.From(Config(("Coding:Review:Families:claude-haiku-5-5", "anthropic-small")));

        Assert.Equal("anthropic-small", options.FamilyOf("claude-haiku-5-5"));
        Assert.Equal("claude", options.FamilyOf("claude-sonnet-5-5"));
    }
}
