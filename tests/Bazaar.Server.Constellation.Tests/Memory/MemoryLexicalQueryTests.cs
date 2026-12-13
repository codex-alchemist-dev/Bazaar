using Bazaar.Server.Constellation.Memory.Context;

namespace Bazaar.Server.Constellation.Tests.Memory;

/// <summary>The lexical seed query builder (docs/design/64-gpu-graph-retrieval.md section 3A.1): an OR of content words, always safe for <c>to_tsquery</c>.</summary>
public sealed class MemoryLexicalQueryTests
{
    [Fact]
    public void A_realistic_trigger_message_becomes_an_OR_of_its_content_words()
    {
        string? query = MemoryLexicalQuery.Build("Can you start the soak run on the lab cluster tonight?");

        Assert.Equal("soak | run | lab | cluster", query);
    }

    [Fact]
    public void Terms_are_lower_cased_deduplicated_and_in_first_seen_order()
    {
        Assert.Equal(["deploy", "backoff", "http2"], MemoryLexicalQuery.Terms("Deploy DEPLOY with backoff, deploy http2"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("can you please?")]
    [InlineData("a b it is")]
    public void A_message_without_content_words_builds_no_query(string? text)
    {
        Assert.Null(MemoryLexicalQuery.Build(text));
    }

    [Fact]
    public void Query_syntax_in_the_message_cannot_reach_the_tsquery()
    {
        string? query = MemoryLexicalQuery.Build("'; DROP TABLE x; -- & !secret | (a:*) <-> \"quoted phrase\" -word");

        Assert.Equal("drop | table | secret | quoted | phrase | word", query);
        Assert.Matches("^[a-z0-9]+( \\| [a-z0-9]+)*$", query!);
    }

    [Fact]
    public void Non_ascii_letters_stay_inside_their_term()
    {
        Assert.Equal(["café", "cluster"], MemoryLexicalQuery.Terms("café cluster"));
    }

    [Fact]
    public void A_very_long_message_is_capped()
    {
        string text = string.Join(' ', Enumerable.Range(0, 500).Select(i => "word" + i));

        Assert.Equal(MemoryLexicalQuery.MaxTerms, MemoryLexicalQuery.Terms(text).Count);
    }
}
