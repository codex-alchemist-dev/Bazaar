using System.Text.RegularExpressions;

namespace Bazaar.Client.Theme.Tests;

/// <summary>
/// Doc 93, Everything is a Rubedo-overridable token, and doc 101 section 6: views reference tokens by name only. This scans client view
/// source for literal colours and motion durations. It covers every <c>src/Bazaar.Client.*.Avalonia</c> project, found on disk so a new
/// project joins on its own, plus the view projects that carry no Avalonia suffix (<see cref="_namedProjects"/>). The scan is plain text
/// and needs no Avalonia.
/// </summary>
public partial class ViewLiteralScanTests
{
    /// <summary>Scanned view projects whose names do not end in <c>.Avalonia</c>.</summary>
    private static readonly string[] _namedProjects =
    [
        "src/Bazaar.Client.Views",
        "src/Bazaar.Client.DesktopChrome",
        "src/Bazaar.Client.Mobile",
        "src/Bazaar.Client.Shell",
        "src/Bazaar.Client.LayoutHost",
        "src/Bazaar.Client.Linux",
        "src/Bazaar.Client.Windows",
    ];

    /// <summary>Files that are the token-resolution point or the built-in theme definitions, so they hold colour text by design.</summary>
    private static readonly string[] _allowed = ["ViewTheme.cs", "ChromeTheme.cs", "BuiltInThemes.cs"];

    /// <summary>
    /// Sources outside the rule by design, as repo paths (a trailing slash takes a whole folder). Keep this narrow: each entry says why.
    /// </summary>
    private static readonly string[] _allowedSources =
    [
        // The theme applier and the Fluent mapping: they turn token values into colours, brushes and durations.
        "src/Bazaar.Client.Theme.Avalonia/",

        // The terminal ANSI palette is its own token family (doc 55, section 5.4) with built-in fallbacks.
        "src/Bazaar.Client.Calcinato.Avalonia/TerminalPalette.cs",

        // The Constellation sky's renderer palette: the black ground and the star titles stay the same on every app theme (doc 19).
        "src/Bazaar.Client.Constellation.Avalonia/ConstellationSkyPalette.cs",

        // Builds material brushes from the material.* tokens (tint at the material opacity): a token-resolution point.
        "src/Bazaar.Client.Materials.Avalonia/MaterialBrushes.cs",
    ];

    /// <summary>
    /// Cleaned by another revamp unit; the coordinator empties this list when that unit lands. A pending project is still scanned and its
    /// hits are reported in the test output, but they do not fail the build yet.
    /// </summary>
    private static readonly string[] _pendingProjects =
    [
        "src/Bazaar.Client.Gc.Avalonia",
        "src/Bazaar.Client.Chat.Avalonia",
        "src/Bazaar.Client.Chat.Attachments.Avalonia",
        "src/Bazaar.Client.Dashboard.Avalonia",
        "src/Bazaar.Client.RyuseiFuda.Avalonia",
        "src/Bazaar.Client.SignIn.Avalonia",
        "src/Bazaar.Client.CompanySetup.Avalonia",
        "src/Bazaar.Client.Walkthrough.Avalonia",
        "src/Bazaar.Client.FirstTask.Avalonia",
        "src/Bazaar.Client.Skills.Avalonia",
        "src/Bazaar.Client.Vault.Avalonia",
        "src/Bazaar.Client.Settings.Avalonia",
        "src/Bazaar.Client.Shell",
        "src/Bazaar.Client.LayoutHost",
        "src/Bazaar.Client.Linux",
        "src/Bazaar.Client.Windows",
        "src/Bazaar.Client.GitGui.Avalonia",
        "src/Bazaar.Client.GitSolarSystem.Avalonia",
        "src/Bazaar.Client.DiffViewer.Avalonia",
        "src/Bazaar.Client.PullRequests.Avalonia",
        "src/Bazaar.Client.Support.Avalonia",
        "src/Bazaar.Client.Alerts.Avalonia",
        "src/Bazaar.Client.StatusIncidents.Avalonia",
        "src/Bazaar.Client.Watchdog.Avalonia",
        "src/Bazaar.Client.Twin.Avalonia",
        "src/Bazaar.Client.Annotation.Avalonia",
        "src/Bazaar.Client.SleepWake.Avalonia",
        "src/Bazaar.Client.Reimport.Avalonia",
        "src/Bazaar.Client.Org.Avalonia",
        "src/Bazaar.Client.Observatory.Avalonia",
        "src/Bazaar.Client.TimeMachine.Avalonia",
    ];

    /// <summary>
    /// A trailing comment that marks a <see cref="TimeSpan"/> literal as a behaviour timing (a poll, a debounce, a gesture threshold, a
    /// render tick), not a motion duration a theme could tune. It exempts the duration match on its line only; colours still fail.
    /// </summary>
    private const string _notMotionMarker = "// not motion:";

    // A hex colour, a colour built from channel values, a named brush or colour other than Transparent (no theme can recolour
    // "nothing"), and a motion duration written as a number.
    [GeneratedRegex(@"#[0-9A-Fa-f]{6}(?:[0-9A-Fa-f]{2})?\b|Color\.(?:FromRgb|FromArgb)\(|(?<!\w)(?:Brushes|Colors)\.(?!Transparent\b)\w+")]
    private static partial Regex ColourLiteral();

    // A duration is flagged when its argument starts with a digit. A duration routed through a named constant is a known gap, on
    // purpose: telling a motion constant from a behaviour constant needs semantics a text scan does not have, and a fixed
    // TimeSpan.From* call over every view would flag every poll and timeout. Review catches those; motion goes through the
    // motion.* tokens.
    [GeneratedRegex(@"TimeSpan\.From\w+\(\s*[0-9]|Duration\s*=\s*[0-9]")]
    private static partial Regex DurationLiteral();

    // A render clock is a frame interval (the 60 Hz tick of the Constellation and Git solar system canvases), not a motion duration
    // a theme could tune. Only an assignment to a member named FrameInterval is exempt, and only from the duration rule.
    [GeneratedRegex(@"\bFrameInterval\s*=\s*TimeSpan\.FromMilliseconds\(")]
    private static partial Regex RenderClock();

    [Fact]
    public void View_source_has_no_literal_colours_or_durations()
    {
        string root = FindRepoRoot();
        var failing = new List<string>();
        var pending = new List<string>();
        foreach (string project in ScannedProjects(root))
        {
            var hits = ScanProject(root, project);
            (_pendingProjects.Contains(project, StringComparer.Ordinal) ? pending : failing).AddRange(hits);
        }

        if (pending.Count > 0)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{pending.Count} literal(s) in projects another revamp unit is still cleaning:{Environment.NewLine}{string.Join(Environment.NewLine, pending)}");
        }

        Assert.True(failing.Count == 0, $"Literal colours or durations in view source (use theme tokens):{Environment.NewLine}{string.Join(Environment.NewLine, failing)}");
    }

    [Fact]
    public void Scanned_projects_are_found_on_disk()
    {
        var scanned = ScannedProjects(FindRepoRoot());

        Assert.Contains("src/Bazaar.Client.Mail.Avalonia", scanned);
        Assert.Contains("src/Bazaar.Client.Constellation.Avalonia", scanned);
        Assert.Contains("src/Bazaar.Client.Mobile", scanned);
        Assert.Contains("src/Bazaar.Client.Views", scanned);
        Assert.DoesNotContain("src/Bazaar.Client.Theme", scanned);
        Assert.True(scanned.Count > 60, $"Only {scanned.Count} projects were found to scan.");
    }

    [Fact]
    public void Each_pending_project_still_exists_and_is_scanned()
    {
        string root = FindRepoRoot();
        var scanned = ScannedProjects(root);

        Assert.All(_pendingProjects, project => Assert.Contains(project, scanned));
        Assert.Equal(_pendingProjects.Length, _pendingProjects.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Each_allowed_source_still_exists()
    {
        string root = FindRepoRoot();

        Assert.All(_allowedSources, source => Assert.True(
            source.EndsWith('/') ? Directory.Exists(Path.Combine(root, source)) : File.Exists(Path.Combine(root, source)),
            $"{source} is allowlisted but no longer exists; remove it from the list."));
    }

    [Fact]
    public void A_hit_names_its_file_and_line()
    {
        var hits = Scan("var a = 1;\nvar b = Brushes.Red;\n").ToList();

        Assert.Equal((2, "Brushes.Red"), Assert.Single(hits));
    }

    [Theory]
    [InlineData("var c = \"#FF8800\";", true)]
    [InlineData("var c = \"#FF880080\";", true)]
    [InlineData("var b = Brushes.Red;", true)]
    [InlineData("var b = Avalonia.Media.Brushes.Gray;", true)]
    [InlineData("var c = Colors.White;", true)]
    [InlineData("var d = TimeSpan.FromMilliseconds(200);", true)]
    [InlineData("var d = TimeSpan.FromSeconds( 3);", true)]
    [InlineData("var a = new Animation { Duration = 200 };", true)]
    [InlineData("var c = Color.FromRgb(1, 2, 3);", true)]
    [InlineData("var b = theme.Brush(\"color.accent.default\");", false)]
    [InlineData("var d = theme.Duration(\"motion.duration.sheet\");", false)]
    [InlineData("Background = Brushes.Transparent;", false)]
    [InlineData("var c = Colors.Transparent;", false)]
    [InlineData("panel.Background = MaterialBrushes.For(theme, surface, decision);", false)]
    [InlineData("var t = TimeSpan.FromMilliseconds(e.Timestamp);", false)]
    [InlineData("var d = TimeSpan.FromMilliseconds(Number(\"motion.duration.hover\"));", false)]
    [InlineData("var t = TimeSpan.FromSeconds(5); // not motion: the live poll", false)]
    [InlineData("var b = Brushes.Red; // not motion: a colour is still a literal", true)]
    [InlineData("var t = TimeSpan.FromSeconds(5); // the live poll", true)]
    [InlineData("    public static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);", false)]
    [InlineData("GitSolarCanvas.FrameInterval = TimeSpan.FromMilliseconds(16);", false)]
    [InlineData("var frameDelay = TimeSpan.FromMilliseconds(16);", true)]
    [InlineData("FrameInterval = TimeSpan.FromMilliseconds(16); var b = Brushes.Red;", true)]
    public void Scanner_flags_literals_and_not_token_lookups(string line, bool flagged)
    {
        Assert.Equal(flagged, Scan(line).Any());
    }

    [Fact]
    public void Comments_are_not_flagged()
    {
        Assert.Empty(Scan("/// the theme writes #RRGGBBAA, e.g. #FF8800AA\n// TimeSpan.FromSeconds(1) is banned here\n"));
    }

    /// <summary>Every <c>src/Bazaar.Client.*.Avalonia</c> folder plus <see cref="_namedProjects"/>, as repo paths with forward slashes.</summary>
    private static List<string> ScannedProjects(string root) =>
        Directory.EnumerateDirectories(Path.Combine(root, "src"), "Bazaar.Client.*.Avalonia", SearchOption.TopDirectoryOnly)
            .Select(path => "src/" + Path.GetFileName(path))
            .Concat(_namedProjects.Where(project => Directory.Exists(Path.Combine(root, project))))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<string> ScanProject(string root, string project)
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, project), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal)
                || _allowed.Contains(Path.GetFileName(file), StringComparer.Ordinal)
                || _allowedSources.Any(source => source.EndsWith('/') ? relative.StartsWith(source, StringComparison.Ordinal) : relative == source))
            {
                continue;
            }

            foreach (var (line, hit) in Scan(File.ReadAllText(file)))
            {
                yield return $"{relative}:{line}: {hit}";
            }
        }
    }

    /// <summary>Each literal in <paramref name="source"/> with its 1-based line number. Comment lines are skipped.</summary>
    private static IEnumerable<(int Line, string Hit)> Scan(string source)
    {
        string[] lines = source.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            Match match = ColourLiteral().Match(line);
            if (!match.Success && !line.Contains(_notMotionMarker, StringComparison.Ordinal) && !RenderClock().IsMatch(line))
            {
                match = DurationLiteral().Match(line);
            }

            if (match.Success)
            {
                yield return (index + 1, match.Value);
            }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
