using System.Text.Json.Nodes;
using Bazaar.Client.Theme;

namespace Bazaar.Client.Theme.Tests;

/// <summary>
/// schemaVersion 4, the phone type scale (doc 93 "Type, spacing and shape": body 15/22 on phone, small 12, headings 22 and 18; doc 101
/// section 6.1), and the doc 93 phone colour names the generator installs as aliases of the shared tokens.
/// </summary>
public class ThemeV4Tests
{
    public static TheoryData<string> Bundled => new(BundledThemes.Names);

    [Theory]
    [MemberData(nameof(Bundled))]
    public void Bundled_themes_carry_the_doc_93_phone_scale(string name)
    {
        ThemeDefinition theme = BundledThemes.Load(name);

        Assert.Equal("15", theme.Tokens["font.size.phone.body"]);
        Assert.Equal("12", theme.Tokens["font.size.phone.small"]);
        Assert.Equal("18", theme.Tokens["font.size.phone.heading"]);
        Assert.Equal("22", theme.Tokens["font.size.phone.title"]);
        Assert.Equal("22", theme.Tokens["font.lineheight.phone.body"]);
        Assert.Equal("14", theme.Tokens["font.size.body"]); // the desktop ramp is unchanged
        Assert.Equal("16", theme.Tokens["font.size.heading"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Older_files_without_the_phone_tokens_gain_the_doc_93_values(int version)
    {
        string json = AsVersion("graphite", version);

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.True(result.IsValid, Describe(result));
        Assert.Equal(ThemeTokens.SchemaVersion, result.Definition!.SchemaVersion);
        Assert.Equal(ThemeTokens.Required.Count, result.Definition.Tokens.Count);
        Assert.Equal("15", result.Definition.Tokens["font.size.phone.body"]);
        Assert.Equal("12", result.Definition.Tokens["font.size.phone.small"]);
        Assert.Equal("18", result.Definition.Tokens["font.size.phone.heading"]);
        Assert.Equal("22", result.Definition.Tokens["font.size.phone.title"]);
        Assert.Equal("22", result.Definition.Tokens["font.lineheight.phone.body"]);
    }

    [Fact]
    public void V1_fixture_gains_the_phone_scale()
    {
        ThemeDefinition theme = ThemeValidator.Validate(ThemeFixtures.Read("light.theme.json")).Definition!;

        Assert.Equal("15", theme.Tokens["font.size.phone.body"]);
        Assert.Equal("22", theme.Tokens["font.lineheight.phone.body"]);
    }

    [Fact]
    public void V3_file_may_not_carry_phone_tokens()
    {
        string json = AsVersion("void", 3, root => Tokens(root)["font.size.phone.body"] = 15);

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/font.size.phone.body" && i.Code == "unknown-token");
    }

    [Fact]
    public void V4_file_must_hold_every_phone_token()
    {
        string json = Mutate("void", root => Tokens(root).Remove("font.size.phone.heading"));

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/font.size.phone.heading" && i.Code == "missing-token");
    }

    [Theory]
    [InlineData("font.size.phone.body", "7")]
    [InlineData("font.size.phone.small", "65")]
    [InlineData("font.size.phone.heading", "\"18\"")]
    [InlineData("font.size.phone.title", "-1")]
    [InlineData("font.lineheight.phone.body", "97")]
    public void Phone_sizes_out_of_range_are_rejected(string token, string value)
    {
        string json = Mutate("void", root => Tokens(root)[token] = JsonNode.Parse(value));

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/" + token && i.Code == "bad-value");
    }

    [Fact]
    public void Phone_body_line_shorter_than_its_text_is_rejected()
    {
        string json = Mutate("void", root => Tokens(root)["font.lineheight.phone.body"] = 14);

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/font.lineheight.phone.body" && i.Code == "phone-line-height");
    }

    [Fact]
    public void Phone_body_line_equal_to_its_text_is_allowed()
    {
        string json = Mutate("void", root => Tokens(root)["font.lineheight.phone.body"] = 15);

        Assert.True(ThemeValidator.Validate(json).IsValid);
    }

    [Theory]
    [MemberData(nameof(Bundled))]
    public void Each_doc_93_alias_carries_its_shared_tokens_colour(string name)
    {
        ThemeDefinition theme = BundledThemes.Load(name);
        var entries = AvaloniaThemeGenerator.Entries(theme);

        Assert.Equal(
            ["Accent", "Coach.Scrim", "Coach.Surface", "Coach.Text", "Strip.Surface", "Strip.Text", "Strip.TextMuted"],
            AvaloniaThemeGenerator.Aliases.Select(a => a.Name).Order(StringComparer.Ordinal));
        foreach (AvaloniaThemeAlias alias in AvaloniaThemeGenerator.Aliases)
        {
            AvaloniaThemeEntry entry = Assert.Single(entries, e => e.Alias == alias.Name);
            Assert.Equal(TokenKind.Colour, entry.Kind);
            Assert.Equal("Bazaar." + alias.Name, entry.BrushKey);
            Assert.Equal(alias.BrushKey, entry.BrushKey);
            Assert.Equal("Bazaar." + alias.Name + ".Color", entry.Key);
            Assert.Equal(AvaloniaThemeGenerator.AvaloniaColour(theme.Tokens[alias.Token]), entry.Value);
            Assert.Equal(entries.Single(e => e.Alias is null && e.Token == alias.Token).Value, entry.Value);
        }
    }

    [Fact]
    public void Aliases_name_the_doc_93_keys_and_point_at_colour_tokens()
    {
        var colours = ThemeTokens.Required.Where(s => s.Kind == TokenKind.Colour).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

        Assert.All(AvaloniaThemeGenerator.Aliases, alias => Assert.Contains(alias.Token, colours));
        Assert.Equal("material.tint", AvaloniaThemeGenerator.Aliases.Single(a => a.Name == "Strip.Surface").Token);
        Assert.Equal("color.accent.default", AvaloniaThemeGenerator.Aliases.Single(a => a.Name == "Accent").Token);
        Assert.Equal("color.surface.overlay", AvaloniaThemeGenerator.Aliases.Single(a => a.Name == "Coach.Surface").Token);
    }

    private static string Describe(ThemeLoadResult result) =>
        string.Join("; ", result.Issues.Select(i => $"{i.Path} {i.Code} {i.Message}"));

    private static string Mutate(string bundled, Action<JsonObject> change)
    {
        JsonObject root = JsonNode.Parse(BundledThemes.ReadJson(bundled))!.AsObject();
        change(root);
        return root.ToJsonString();
    }

    /// <summary>A bundled theme written back as a file of <paramref name="version"/>: every later token removed.</summary>
    private static string AsVersion(string bundled, int version, Action<JsonObject>? change = null) => Mutate(bundled, root =>
    {
        root["schemaVersion"] = version;
        foreach (TokenSpec spec in ThemeTokens.Required.Where(spec => spec.Since > version))
        {
            Tokens(root).Remove(spec.Name);
        }

        change?.Invoke(root);
    });

    private static JsonObject Tokens(JsonObject root) => root["tokens"]!.AsObject();
}
