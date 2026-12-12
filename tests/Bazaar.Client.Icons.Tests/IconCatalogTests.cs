namespace Bazaar.Client.Icons.Tests;

/// <summary>The icon catalogue (docs/design/100 section 4, Icons): complete, well formed, inside the padded grid and with no repeats.</summary>
public class IconCatalogTests
{
    // Doc 100 section 4 names these; the shell, chat, board and dashboard units need the rest.
    private static readonly string[] _requiredKeys =
    [
        "chat", "dashboard", "board", "constellation", "vault", "schedule", "roadmap", "workday", "skills", "settings", "search", "send",
        "attach", "bell", "check", "alert", "clock", "user", "agent", "hash", "link", "lock", "more",
        "chevron-left", "chevron-right", "chevron-down", "plus", "close", "git-branch", "pull-request", "terminal", "code", "approval",
        "inbox", "archive", "star", "filter", "sparkles", "keyboard", "circle", "dot-filled", "edit", "trash", "external-link", "refresh",
        "sidebar", "panel-right", "command",
    ];

    public static TheoryData<IconKind> Kinds() => [.. IconCatalog.All];

    [Fact]
    public void Catalogue_holds_every_required_icon()
    {
        var missing = _requiredKeys.Where(k => !IconCatalog.TryFromKey(k, out _)).ToArray();

        Assert.True(missing.Length == 0, "Missing icons: " + string.Join(", ", missing));
        Assert.Equal(_requiredKeys.Length, IconCatalog.All.Count);
    }

    [Fact]
    public void All_lists_every_defined_kind_once()
    {
        Assert.Equal(Enum.GetValues<IconKind>(), IconCatalog.All);
        Assert.Equal(IconCatalog.All.Count, IconCatalog.All.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Path_data_follows_the_svg_path_grammar(IconKind kind)
    {
        var data = IconCatalog.PathData(kind);

        var result = SvgPathReader.Read(data);

        Assert.True(result.Subpaths >= 1);
        Assert.True(result.Commands >= 2, $"{kind} has no drawing commands.");
    }

    // The 24 grid keeps about 2 units of optical padding; with half the stroke added, ink stays inside 1..23.
    [Theory]
    [MemberData(nameof(Kinds))]
    public void Geometry_stays_inside_the_padded_grid(IconKind kind)
    {
        var bounds = SvgPathReader.Read(IconCatalog.PathData(kind)).Bounds;
        const double min = 2.5, max = 21.5;

        Assert.True(
            bounds.Left >= min && bounds.Top >= min && bounds.Right <= max && bounds.Bottom <= max,
            $"{kind} spans {bounds}, outside {min}..{max}.");
    }

    // A glyph that fills too little of the grid reads smaller than its neighbours at 16 px.
    [Theory]
    [MemberData(nameof(Kinds))]
    public void Geometry_fills_the_grid(IconKind kind)
    {
        var bounds = SvgPathReader.Read(IconCatalog.PathData(kind)).Bounds;
        var extent = Math.Max(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);

        Assert.True(extent >= 9, $"{kind} only spans {extent:0.##} units.");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Path_data_uses_absolute_commands_only(IconKind kind)
    {
        var relative = IconCatalog.PathData(kind).Where(c => char.IsAsciiLetterLower(c)).ToArray();

        Assert.Empty(relative);
    }

    [Fact]
    public void No_two_icons_share_geometry()
    {
        var repeats = IconCatalog.All.GroupBy(IconCatalog.PathData).Where(g => g.Count() > 1).Select(g => string.Join(" = ", g)).ToArray();

        Assert.True(repeats.Length == 0, "Icons with the same geometry: " + string.Join("; ", repeats));
    }

    [Fact]
    public void Undefined_kinds_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IconCatalog.PathData((IconKind)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => IconCatalog.DisplayName((IconKind)int.MaxValue));
    }

    [Theory]
    [InlineData(IconKind.Chat, "Chat", "chat")]
    [InlineData(IconKind.PullRequest, "Pull request", "pull-request")]
    [InlineData(IconKind.DotFilled, "Dot filled", "dot-filled")]
    [InlineData(IconKind.ExternalLink, "External link", "external-link")]
    public void Names_and_keys_read_as_words(IconKind kind, string displayName, string key)
    {
        Assert.Equal(displayName, IconCatalog.DisplayName(kind));
        Assert.Equal(key, IconCatalog.Key(kind));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_key_round_trips(IconKind kind)
    {
        Assert.True(IconCatalog.TryFromKey(IconCatalog.Key(kind).ToUpperInvariant(), out var found));
        Assert.Equal(kind, found);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-icon")]
    public void Unknown_keys_are_not_found(string? key) => Assert.False(IconCatalog.TryFromKey(key, out _));

    [Fact]
    public void Only_the_filled_dot_is_solid()
    {
        Assert.Equal([IconKind.DotFilled], IconCatalog.All.Where(IconCatalog.IsSolid));
    }

    [Theory]
    [InlineData(24, 1.75)]
    [InlineData(16, 1.75 * 16 / 24)]
    [InlineData(12, 0.875)]
    public void Stroke_scales_with_size(double size, double expected) =>
        Assert.Equal(expected, IconCatalog.StrokeWidthFor(size), 9);

    [Fact]
    public void Reader_rejects_malformed_data()
    {
        Assert.Throws<FormatException>(() => SvgPathReader.Read("L1 1"));
        Assert.Throws<FormatException>(() => SvgPathReader.Read("M1 1 L2"));
        Assert.Throws<FormatException>(() => SvgPathReader.Read("M1 1 A2 2 0 2 0 3 3"));
        Assert.Throws<FormatException>(() => SvgPathReader.Read("M1 1 X2 2"));
        Assert.Throws<FormatException>(() => SvgPathReader.Read("M1 1 L. 2"));
    }

    [Fact]
    public void Reader_measures_arcs_by_their_sweep()
    {
        // A full circle of radius 3 around (12, 12), drawn as two half arcs.
        var bounds = SvgPathReader.Read("M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12 Z").Bounds;

        Assert.Equal(9, bounds.Left, 3);
        Assert.Equal(15, bounds.Right, 3);
        Assert.Equal(9, bounds.Top, 3);
        Assert.Equal(15, bounds.Bottom, 3);
    }
}
