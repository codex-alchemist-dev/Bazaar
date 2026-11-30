namespace Bazaar.Client.Mail.Tests;

public class MailTextTests
{
    [Fact]
    public void Control_and_format_characters_are_removed()
    {
        var hostile = "a\u0000b\u001bc\u0007d\u202Ee\u200Bf\u0085g\u2028h";

        Assert.Equal("abcdef g h", MailText.Clean(hostile, 100));
    }

    [Fact]
    public void Single_line_turns_breaks_into_spaces_and_multiline_keeps_them()
    {
        Assert.Equal("one two three four", MailText.Clean("one\ntwo\r\nthree\rfour", 100));
        Assert.Equal("one\ntwo\nthree\nfour", MailText.Clean("one\ntwo\r\nthree\rfour", 100, multiline: true));
        Assert.Equal("a b", MailText.Clean("a\tb", 100, multiline: true));
    }

    [Fact]
    public void Markup_is_left_as_literal_text()
    {
        const string markup = "<b>bold</b> <img src=\"http://track.example/x.png\"> {Binding Path} [link](http://x.example)";

        Assert.Equal(markup, MailText.Clean(markup, 500));
    }

    [Fact]
    public void Long_text_is_cut_at_the_cap_with_a_mark()
    {
        var cleaned = MailText.Clean(new string('x', 1000), 50);

        Assert.Equal(50, cleaned.Length);
        Assert.EndsWith(MailText.Ellipsis.ToString(), cleaned, StringComparison.Ordinal);
        Assert.Equal(new string('x', 50), MailText.Clean(new string('x', 50), 50));
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var cleaned = MailText.Clean(new string('x', 48) + "\U0001F600\U0001F600", 50);

        Assert.True(cleaned.Length <= 50);
        Assert.DoesNotContain(cleaned.EnumerateRunes(), r => r.Value == 0xFFFD);
    }

    [Fact]
    public void Unpaired_surrogates_and_null_are_handled()
    {
        Assert.Equal("ab", MailText.Clean("a\uD800b", 10));
        Assert.Equal(string.Empty, MailText.Clean(null, 10));
    }

    [Fact]
    public void Link_shows_ascii_host_and_full_url_and_marks_non_web_text()
    {
        var web = MailLinkDisplay.Create("https://Example.org/a?b=1");
        Assert.True(web.IsWebLink);
        Assert.Equal("example.org", web.Host);
        Assert.Equal("example.org: https://Example.org/a?b=1", web.Display);

        var lookalike = MailLinkDisplay.Create("https://p\u0430ypal.example/login");
        Assert.StartsWith("xn--", lookalike.Host, StringComparison.Ordinal);

        var script = MailLinkDisplay.Create("javascript:alert(1)");
        Assert.False(script.IsWebLink);
        Assert.Equal("unknown host", script.Host);
        Assert.Equal("javascript:alert(1)", script.Url);

        Assert.False(MailLinkDisplay.Create("not a url\u0000").IsWebLink);
    }
}
