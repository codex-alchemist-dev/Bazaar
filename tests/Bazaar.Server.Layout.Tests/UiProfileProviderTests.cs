using Bazaar.Contracts.Wire;
using Bazaar.Server.Layout;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Layout.Tests;

public sealed class UiProfileProviderTests
{
    private static readonly UiProfileContext _ctx = new("android", "p1");

    private sealed class Part(string id, Func<UiContribution> make) : IUiProfileContribution
    {
        public string Id => id;

        public ValueTask<UiContribution> ContributeAsync(UiProfileContext context, CancellationToken cancellationToken) => new(make());
    }

    [Fact]
    public async Task No_contribution_still_serves_every_default_posture()
    {
        var profile = await new UiProfileProvider([]).GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.Equal("android", profile.DeviceClass);
        foreach (var posture in new[] { "folded", "unfolded", "half-open", "compact", "regular", "wide" })
        {
            Assert.Contains(profile.Variants, v => v.Posture == posture);
        }
    }

    [Fact]
    public async Task Contributions_merge_and_a_later_widget_with_the_same_id_wins()
    {
        var a = new Part("a", () => new UiContribution(StartScreen: [new UiWidget("w", "x", "1")]));
        var b = new Part("b", () => new UiContribution(StartScreen: [new UiWidget("w", "y", null), new UiWidget("v", "z", null)]));
        var profile = await new UiProfileProvider([a, b]).GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.Equal(["y", "z"], profile.StartScreen.Select(w => w.Kind));
    }

    [Fact]
    public async Task A_contribution_can_replace_one_posture_layout()
    {
        var node = new UiVariant("folded", [new UiLayoutNode(0, null, null, "kanban", "k")]);
        var part = new Part("a", () => new UiContribution(Variants: [node]));
        var profile = await new UiProfileProvider([part]).GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.Equal("kanban", profile.Variants.Single(v => v.Posture == "folded").Nodes.Single().PaneKind);
    }

    [Fact]
    public async Task A_throwing_contribution_is_skipped()
    {
        var bad = new Part("bad", () => throw new InvalidOperationException("boom"));
        var good = new Part("good", () => new UiContribution(Navigation: [new UiNavItem("n", "N", "gc")]));
        var profile = await new UiProfileProvider([bad, good]).GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.Contains(profile.Navigation, n => n.Id == "n");
    }

    [Fact]
    public async Task Revision_holds_while_content_is_stable_and_rises_when_it_changes()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1));
        var title = "A";
        var part = new Part("a", () => new UiContribution(Navigation: [new UiNavItem("n", title, "gc")]));
        var provider = new UiProfileProvider([part], clock);
        var first = await provider.GetAsync(_ctx, TestContext.Current.CancellationToken);
        var again = await provider.GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.Equal(first.Revision, again.Revision);
        title = "B";
        var changed = await provider.GetAsync(_ctx, TestContext.Current.CancellationToken);
        Assert.True(changed.Revision > first.Revision);
    }

    [Fact]
    public async Task Revision_is_per_person()
    {
        var provider = new UiProfileProvider([new Part("a", () => new UiContribution())]);
        var one = await provider.GetAsync(_ctx, TestContext.Current.CancellationToken);
        var two = await provider.GetAsync(_ctx with { PrincipalId = "p2" }, TestContext.Current.CancellationToken);
        Assert.NotEqual(one.Revision, two.Revision);
    }

    [Fact]
    public void Manifest_names_the_layout_module()
    {
        Assert.Equal("layout", LayoutComponent.ManifestDefinition.Id);
        Assert.Contains("feature:ui-profile", LayoutComponent.ManifestDefinition.Provides);
    }
}
