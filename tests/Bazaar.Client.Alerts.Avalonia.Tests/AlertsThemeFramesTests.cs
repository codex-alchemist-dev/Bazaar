using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Contracts.Alerts;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Alerts.Avalonia.Tests;

/// <summary>
/// The Alerts pane with the real bundled themes (doc 101 section 6, literal sweep): the rows are raised cards on the theme's
/// surfaces, the tier swatch falls back to the theme's health colour, and a live theme switch recolours the open view. Frames are
/// saved when BAZAAR_SCREENSHOT_DIR is set.
/// </summary>
public sealed class AlertsThemeFramesTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class Feed(AlertFeedSnapshot snapshot) : IAlertFeed
    {
        public ValueTask<AlertFeedSnapshot> ListAsync(CancellationToken cancellationToken) => ValueTask.FromResult(snapshot);

        public ValueTask<AlertActionResult> AcknowledgeAsync(Guid alertId, CancellationToken cancellationToken) => ValueTask.FromResult(new AlertActionResult(AlertActionOutcome.Done));

        public ValueTask<AlertActionResult> SnoozeAsync(Guid alertId, DateTimeOffset until, CancellationToken cancellationToken) => ValueTask.FromResult(new AlertActionResult(AlertActionOutcome.Done));

        public ValueTask<AlertActionResult> ResolveAsync(Guid alertId, CancellationToken cancellationToken) => ValueTask.FromResult(new AlertActionResult(AlertActionOutcome.Done));
    }

    private static AlertDto Dto(string tier, int rank, string kind, string state = "open", bool canAct = true) =>
        new(Guid.NewGuid(), "council", kind, tier, char.ToUpperInvariant(tier[0]) + tier[1..], rank, "Bazaar.brush.alert." + tier, state, "vote:1",
            new Dictionary<string, string> { ["vote"] = "v-17" }, "clean", _now.AddMinutes(-rank * 7), null, 0, canAct);

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_alerts_pane_takes_its_colours_from_the_theme_and_follows_a_live_switch(string theme)
    {
        using var scope = new ThemeScope(theme);
        var red = Dto("red", 3, "council.escalation");
        var yellow = Dto("yellow", 2, "council.escalation", "acknowledged");
        var green = Dto("green", 1, "council.escalation", "snoozed", canAct: false);
        var pane = new AlertsPaneViewModel(new Feed(new AlertFeedSnapshot(AlertFeedStatus.Available, [red, yellow, green])), new FakeTimeProvider(_now));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        var window = Frames.Show(AlertsPaneView.Create(pane));
        Frames.Save(window, $"alerts-{theme}");

        var row = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == $"AlertRow_{red.Id:N}");
        var swatch = row.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TierSwatch");
        var before = ThemeScope.Colour("color.health.failing.background");
        Assert.Equal(ThemeScope.Colour("color.surface.raised"), Colour(row.Background));
        Assert.Equal(before, Colour(swatch.Background));

        ThemeScope.Apply(theme == "void" ? "paper" : "void");
        Assert.NotEqual(before, Colour(swatch.Background));
        Assert.Equal(ThemeScope.Colour("color.health.failing.background"), Colour(swatch.Background));
        Assert.Equal(ThemeScope.Colour("color.surface.raised"), Colour(row.Background));
    }

    private static Color Colour(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
}
