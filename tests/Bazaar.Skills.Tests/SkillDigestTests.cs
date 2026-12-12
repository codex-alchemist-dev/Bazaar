using System.Text;

namespace Bazaar.Skills.Tests;

public sealed class SkillDigestTests
{
    private static SkillFile F(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void The_digest_does_not_depend_on_file_order()
    {
        Assert.Equal(SkillDigest.Compute([F("SKILL.md", "a"), F("notes/b.md", "b")]), SkillDigest.Compute([F("notes/b.md", "b"), F("SKILL.md", "a")]));
    }

    [Fact]
    public void A_changed_added_or_renamed_file_gives_a_new_digest()
    {
        var baseline = SkillDigest.Compute([F("SKILL.md", "a")]);

        Assert.NotEqual(baseline, SkillDigest.Compute([F("SKILL.md", "b")]));
        Assert.NotEqual(baseline, SkillDigest.Compute([F("SKILL.md", "a"), F("x.md", "")]));
        Assert.NotEqual(baseline, SkillDigest.Compute([F("skill.md", "a")]));
    }

    [Fact]
    public void The_digest_is_sha256_over_the_sorted_path_sha_listing()
    {
        var listing = "SKILL.md:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("a"))) + "\n";
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(listing)));

        Assert.Equal(expected, SkillDigest.Compute([F("SKILL.md", "a")]));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/etc/passwd")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    [InlineData("")]
    public void An_unsafe_path_is_refused(string path)
    {
        Assert.Throws<ArgumentException>(() => SkillDigest.Compute([F(path, "x")]));
    }

    [Fact]
    public void A_repeated_path_is_refused()
    {
        Assert.Throws<ArgumentException>(() => SkillDigest.Compute([F("SKILL.md", "a"), F("SKILL.md", "b")]));
    }

    [Theory]
    [InlineData("code-review", true)]
    [InlineData("a", true)]
    [InlineData("Code", false)]
    [InlineData("-x", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    public void Names_are_vault_path_segments(string name, bool valid)
    {
        Assert.Equal(valid, SkillDigest.IsValidName(name));
    }

    [Fact]
    public void Ceilings_name_the_first_limit_broken()
    {
        var ceilings = new SkillCeilings(MaxSkillBytes: 10, MaxFileBytes: 6, MaxFiles: 2);

        Assert.Null(ceilings.Violation([F("a", "123456")]));
        Assert.Equal("file_too_large", ceilings.Violation([F("a", "1234567")]));
        Assert.Equal("skill_too_large", ceilings.Violation([F("a", "123456"), F("b", "12345")]));
        Assert.Equal("too_many_files", ceilings.Violation([F("a", ""), F("b", ""), F("c", "")]));
    }

    [Fact]
    public void The_description_comes_from_front_matter_or_the_first_prose_line()
    {
        Assert.Equal("Does X.", SkillText.Description("---\nname: x\ndescription: \"Does X.\"\n---\n# T\nbody"));
        Assert.Equal("First prose line.", SkillText.Description("# Title\n\nFirst prose line.\nmore"));
        Assert.Null(SkillText.Description("# only heading"));
    }
}
