using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.Client.Theme;

namespace Bazaar.Client.Theme.Tests;

/// <summary>
/// schemaVersion 3, the semantic layer (doc 93 Theme file additions, doc 100 section 4): surface ladder, border, text, accent
/// and state roles, focus ring, elevation, type scale and row sizes; v1 and v2 files migrate by deriving them.
/// </summary>
public class ThemeV3Tests
{
    public static TheoryData<string> Bundled => new(BundledThemes.Names);

    [Fact]
    public void V1_file_gains_derived_v3_tokens_that_follow_its_own_palette()
    {
        ThemeDefinition dark = Load(ThemeFixtures.Read("dark.theme.json"));
        ThemeDefinition light = Load(ThemeFixtures.Read("light.theme.json"));

        Assert.Equal(ThemeTokens.Required.Count, dark.Tokens.Count);
        Assert.Equal(ThemeTokens.SchemaVersion, dark.SchemaVersion);

        // Dark lifts surfaces toward the text (lighter), light lifts them toward white: either way raised and overlay sit
        // further from the ground than the surface does.
        Assert.True(Luminance(dark, "color.surface.raised") > Luminance(dark, "color.background.surface"));
        Assert.True(Luminance(dark, "color.surface.overlay") > Luminance(dark, "color.surface.raised"));
        Assert.True(Luminance(light, "color.surface.raised") >= Luminance(light, "color.background.surface")); // already white
        Assert.True(Luminance(light, "color.surface.sunken") < Luminance(light, "color.background.base"));

        // The accent states and the selection fill come from the file's own accent; the ring is the accent when it shows.
        Assert.Equal(dark.Tokens["color.accent.default"], dark.Tokens["color.focus.ring"]);
        Assert.NotEqual(dark.Tokens["color.accent.default"], dark.Tokens["color.accent.hover"]);
        Assert.Equal("Space Grotesk", dark.Tokens["font.family.heading"]);
        Assert.Equal("44", dark.Tokens["layout.listrow.height"]);
        Assert.Equal("0.5", dark.Tokens["elevation.raised.opacity"]);
        Assert.Equal("0.08", light.Tokens["elevation.raised.opacity"]);
    }

    [Fact]
    public void V2_file_keeps_its_v2_values_and_gains_the_v3_tokens()
    {
        string json = AsV2("graphite", root => Tokens(root)["motion.duration.sheet"] = 400);

        ThemeDefinition theme = Load(json);

        Assert.Equal(ThemeTokens.SchemaVersion, theme.SchemaVersion);
        Assert.Equal("400", theme.Tokens["motion.duration.sheet"]);
        Assert.Equal("auto", theme.Tokens["material.mode"]);
        Assert.Equal(BundledThemes.Load("graphite").Tokens["color.hue.5"], theme.Tokens["color.hue.5"]);
        Assert.Equal(ThemeTokens.Required.Count, theme.Tokens.Count);
    }

    [Fact]
    public void V2_file_may_not_carry_v3_tokens()
    {
        string json = AsV2("void", root => Tokens(root)["color.surface.raised"] = "#14171F");

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/color.surface.raised" && i.Code == "unknown-token");
    }

    [Fact]
    public void V3_file_must_hold_every_v3_token()
    {
        string json = Mutate("void", root => Tokens(root).Remove("color.state.selected"));

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/color.state.selected" && i.Code == "missing-token");
    }

    [Theory]
    [InlineData("elevation.raised.y", "65")]
    [InlineData("elevation.overlay.y", "-1")]
    [InlineData("elevation.overlay.blur", "129")]
    [InlineData("elevation.raised.opacity", "1.5")]
    [InlineData("elevation.overlay.opacity", "-0.1")]
    [InlineData("font.size.title", "300")]
    [InlineData("focus.ring.width", "2.5")]
    [InlineData("layout.row.height", "2000")]
    [InlineData("font.family.heading", "\"9 Grotesk\"")]
    [InlineData("color.surface.raised", "\"grey\"")]
    public void Bad_v3_values_are_rejected(string token, string value)
    {
        string json = Mutate("void", root => Tokens(root)[token] = JsonNode.Parse(value));

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/" + token && i.Code == "bad-value");
    }

    [Theory]
    [InlineData("void", "color.text.muted", "#4C525E")]
    [InlineData("void", "color.text.danger", "#7A1E18")]
    [InlineData("void", "color.text.on.accent", "#A7AEBB")]
    [InlineData("void", "color.state.selected", "#8DA9EE")]
    [InlineData("void", "color.accent.subtle", "#7A8294")]
    [InlineData("void", "color.surface.raised", "#5A6272")]
    [InlineData("paper", "color.text.muted", "#8A8378")]
    [InlineData("paper", "color.state.hover", "#57534D")]
    public void Semantic_text_pairs_below_4_5_are_rejected(string bundled, string token, string colour)
    {
        string json = Mutate(bundled, root => Tokens(root)[token] = colour);

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Code == "contrast");
    }

    [Theory]
    [InlineData("color.border.strong", "#3A404C")]
    [InlineData("color.focus.ring", "#262B36")]
    public void Graphic_pairs_below_3_are_rejected(string token, string colour)
    {
        string json = Mutate("void", root => Tokens(root)[token] = colour);

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/" + token && i.Code == "contrast" && i.Message.Contains("3.0:1", StringComparison.Ordinal));
    }

    [Fact]
    public void Graphic_pairs_need_only_3_to_1()
    {
        ThemeDefinition theme = BundledThemes.Load("void");
        double ratio = ThemeValidator.ContrastRatio(theme.Tokens["color.border.strong"], theme.Tokens["color.background.surface"]);

        Assert.InRange(ratio, ThemeTokens.MinimumGraphicContrastRatio, ThemeTokens.MinimumContrastRatio);
    }

    [Fact]
    public void Semantic_contrast_pairs_are_opaque_only()
    {
        string json = Mutate("void", root => Tokens(root)["color.state.hover"] = "#14171E80");

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/color.state.hover" && i.Code == "contrast-alpha");
    }

    [Theory]
    [MemberData(nameof(Bundled))]
    public void Bundled_surface_ladder_steps_away_from_the_ground(string name)
    {
        ThemeDefinition theme = BundledThemes.Load(name);
        string[] ladder = ["color.surface.sunken", "color.background.base", "color.background.surface", "color.surface.raised", "color.surface.overlay"];

        // Dark themes rise in luminance; Paper's base is its darkest ground and its raised layers are whiter.
        double[] values = [.. ladder.Select(token => Luminance(theme, token))];
        for (int i = 2; i < values.Length; i++)
        {
            Assert.True(values[i] > values[i - 1], $"{name}: {ladder[i]} is not above {ladder[i - 1]}");
        }

        Assert.True(values[0] <= values[1], $"{name}: sunken is above base");
    }

    [Theory]
    [InlineData("color.accent.default", "#2A2A3A", "color.focus.ring", "#89B4FA")] // the ring falls back to text.accent
    [InlineData("color.border.default", "#45475A80", "color.border.default", "#45475A80")] // a translucent border is kept
    [InlineData("color.health.failing.background", "#5A1E1E", "color.text.danger", "color.hue.0")] // danger falls back to the reddest that reads
    [InlineData("color.text.secondary", "#8E92A6", "color.text.muted", "#8E92A6")] // barely passing secondary: muted is the secondary
    public void Migration_derives_passing_tokens_from_awkward_v1_files(string token, string colour, string derived, string expected)
    {
        JsonObject root = JsonNode.Parse(ThemeFixtures.Read("dark.theme.json"))!.AsObject();
        Tokens(root)[token] = colour;
        if (token == "color.health.failing.background")
        {
            Tokens(root)["color.health.failing.text"] = "#FFD9D6";
        }

        ThemeDefinition theme = Load(root.ToJsonString());

        Assert.Equal(expected.StartsWith('#') ? expected : theme.Tokens[expected], theme.Tokens[derived]);
    }

    [Theory]
    [InlineData("#9A9AAA")]
    [InlineData("#9292A2")]
    [InlineData("#A6ADC8")]
    public void Migrated_overlay_never_sits_below_raised(string secondary)
    {
        JsonObject root = JsonNode.Parse(ThemeFixtures.Read("dark.theme.json"))!.AsObject();
        Tokens(root)["color.text.secondary"] = secondary;

        ThemeDefinition theme = Load(root.ToJsonString());

        Assert.True(Luminance(theme, "color.surface.overlay") >= Luminance(theme, "color.surface.raised"));
    }

    [Fact]
    public void Migrated_borders_start_from_the_translucent_border_as_it_shows()
    {
        JsonObject root = JsonNode.Parse(ThemeFixtures.Read("dark.theme.json"))!.AsObject();
        Tokens(root)["color.border.default"] = "#45475A33";

        ThemeDefinition theme = Load(root.ToJsonString());

        string shown = ThemeValidator.Composite("#45475A", 0x33 / 255.0, "#282839");
        Assert.Equal("#45475A33", theme.Tokens["color.border.default"]);
        Assert.True(Luminance(theme, "color.border.subtle") <= ThemeValidator.RelativeLuminance(shown));
    }

    [Fact]
    public void Migration_flattens_a_translucent_accent_onto_the_surface()
    {
        JsonObject root = JsonNode.Parse(ThemeFixtures.Read("dark.theme.json"))!.AsObject();
        Tokens(root)["color.accent.default"] = "#89B4FA80";

        ThemeDefinition theme = Load(root.ToJsonString());

        Assert.Equal(ThemeValidator.Composite("#89B4FA", 128 / 255.0, "#282839"), theme.Tokens["color.accent.default"]);
        Assert.True(ThemeValidator.ContrastRatio(theme.Tokens["color.text.on.accent"], theme.Tokens["color.accent.default"]) >= ThemeTokens.MinimumContrastRatio);
    }

    [Fact]
    public void A_v3_file_needs_an_opaque_accent_because_accent_fills_carry_text()
    {
        string json = Mutate("void", root => Tokens(root)["color.accent.default"] = "#A1BCFF80");

        ThemeLoadResult result = ThemeValidator.Validate(json);

        Assert.Contains(result.Issues, i => i.Path == "/tokens/color.accent.default" && i.Code == "contrast-alpha");
    }

    /// <summary>
    /// Whatever palette a v1 or v2 file carries, as long as its own pairs pass, the derived v3 tokens pass every v3 rule: a
    /// seeded sweep over dark and light palettes.
    /// </summary>
    [Fact]
    public void Derived_tokens_pass_every_contrast_rule_for_any_palette_whose_own_pairs_pass()
    {
        var random = new Random(9301);
        int checkedPalettes = 0;
        for (int attempt = 0; attempt < 20000 && checkedPalettes < 1000; attempt++)
        {
            ThemeBase polarity = attempt % 2 == 0 ? ThemeBase.Dark : ThemeBase.Light;
            Dictionary<string, string> tokens = RandomV2Colours(random, polarity);
            if (!OwnPairsPass(tokens))
            {
                continue;
            }

            ThemeDefaults.Fill(tokens, polarity, 2);
            checkedPalettes++;
            foreach (ContrastPair pair in ThemeTokens.ContrastPairs.Where(pair => tokens.ContainsKey(pair.Foreground) && tokens.ContainsKey(pair.Background)))
            {
                Assert.True(
                    ThemeValidator.ContrastRatio(tokens[pair.Foreground], tokens[pair.Background]) >= ThemeTokens.MinimumContrastRatio,
                    $"{polarity} {pair.Foreground} on {pair.Background}: {tokens[pair.Foreground]} on {tokens[pair.Background]}");
            }

            foreach (ContrastPair pair in ThemeTokens.GraphicContrastPairs)
            {
                Assert.True(
                    ThemeValidator.ContrastRatio(tokens[pair.Foreground], tokens[pair.Background]) >= ThemeTokens.MinimumGraphicContrastRatio,
                    $"{polarity} {pair.Foreground} on {pair.Background}: {tokens[pair.Foreground]} on {tokens[pair.Background]}");
            }
        }

        Assert.True(checkedPalettes >= 200, $"only {checkedPalettes} palettes were checked");
    }

    private static Dictionary<string, string> RandomV2Colours(Random random, ThemeBase polarity)
    {
        bool dark = polarity == ThemeBase.Dark;
        string Pick(int low, int high) => string.Create(
            CultureInfo.InvariantCulture,
            $"#{random.Next(low, high):X2}{random.Next(low, high):X2}{random.Next(low, high):X2}");

        string background = dark ? Pick(0, 0x40) : Pick(0xC8, 0x100);
        string surface = dark ? Pick(0, 0x50) : Pick(0xD0, 0x100);
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["color.background.base"] = background,
            ["color.background.surface"] = surface,
            ["color.background.editor"] = background,
            ["color.text.primary"] = dark ? Pick(0xB0, 0x100) : Pick(0, 0x50),
            ["color.text.secondary"] = dark ? Pick(0x70, 0xE0) : Pick(0x20, 0x80),
            ["color.text.accent"] = dark ? Pick(0x80, 0x100) : Pick(0, 0x70),
            ["color.border.default"] = Pick(0, 0x100),
            ["color.accent.default"] = Pick(0, 0x100),
            ["color.health.failing.background"] = Pick(0, 0x100),
            ["color.health.failing.text"] = Pick(0, 0x100),
            [ThemeTokens.HueToken(0)] = dark ? Pick(0x80, 0x100) : Pick(0, 0x70),
        };
        return tokens;
    }

    /// <summary>The file's own rules that the derivation leans on: its v1 text pairs and its hue 0 on the backgrounds.</summary>
    private static bool OwnPairsPass(Dictionary<string, string> tokens)
    {
        bool Text(string foreground, string background) =>
            ThemeValidator.ContrastRatio(tokens[foreground], tokens[background]) >= ThemeTokens.MinimumContrastRatio;

        return ThemeTokens.ContrastPairs.Where(pair => tokens.ContainsKey(pair.Foreground) && tokens.ContainsKey(pair.Background))
                .All(pair => Text(pair.Foreground, pair.Background))
            && ThemeTokens.HueBackgrounds.All(background => Text(ThemeTokens.HueToken(0), background));
    }

    private static double Luminance(ThemeDefinition theme, string token) => ThemeValidator.RelativeLuminance(theme.Tokens[token]);

    private static ThemeDefinition Load(string json)
    {
        ThemeLoadResult result = ThemeValidator.Validate(json);
        Assert.True(result.IsValid, Describe(result));
        return result.Definition!;
    }

    private static string Describe(ThemeLoadResult result) =>
        string.Join("; ", result.Issues.Select(i => $"{i.Path} {i.Code} {i.Message}"));

    private static string Mutate(string bundled, Action<JsonObject> change)
    {
        JsonObject root = JsonNode.Parse(BundledThemes.ReadJson(bundled))!.AsObject();
        change(root);
        return root.ToJsonString();
    }

    /// <summary>A bundled theme written back as a schemaVersion 2 file: the v3 and later tokens removed.</summary>
    private static string AsV2(string bundled, Action<JsonObject> change)
    {
        return Mutate(bundled, root =>
        {
            root["schemaVersion"] = 2;
            foreach (TokenSpec spec in ThemeTokens.Required.Where(spec => spec.Since >= 3))
            {
                Tokens(root).Remove(spec.Name);
            }

            change(root);
        });
    }

    private static JsonObject Tokens(JsonObject root) => root["tokens"]!.AsObject();
}
