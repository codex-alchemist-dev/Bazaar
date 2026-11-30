using Bazaar.Client.Mobile;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Mobile.Tests;

public sealed class UiProfileMapperTests
{
    private static UiProfile Profile(params UiVariant[] variants) =>
        new(7, "android", new UiThemeRef("default", 1), variants, [], [], [], [], []);

    private static UiVariant Variant(string posture, params string[] kinds) =>
        new(posture, [new UiLayoutNode(0, null, "stack", null, null), .. kinds.Select((k, i) => new UiLayoutNode(i + 1, 0, null, k, k + ".x"))]);

    [Fact]
    public void Picks_the_variant_for_the_posture_in_depth_first_order()
    {
        var phone = UiProfileMapper.ToPhoneProfile(Profile(Variant("folded", "gc"), Variant("unfolded", "nav", "gc")), "unfolded");
        Assert.Equal(7, phone.Revision);
        Assert.Equal(["nav", "gc"], phone.PaneKinds);
    }

    [Fact]
    public void Unknown_posture_falls_back_to_compact_then_first()
    {
        Assert.Equal(["a"], UiProfileMapper.ToPhoneProfile(Profile(Variant("wide", "b"), Variant("compact", "a")), "tent").PaneKinds);
        Assert.Equal(["b"], UiProfileMapper.ToPhoneProfile(Profile(Variant("wide", "b")), "tent").PaneKinds);
    }

    [Fact]
    public void A_profile_with_no_variants_maps_to_an_empty_pager()
    {
        Assert.Empty(UiProfileMapper.ToPhoneProfile(Profile(), "folded").PaneKinds);
    }

    [Fact]
    public void The_mapped_profile_round_trips_through_the_file_cache()
    {
        var dir = Path.Combine(Path.GetTempPath(), "uipm-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new FileProfileCache(dir);
            cache.Save(UiProfileMapper.ToPhoneProfile(Profile(Variant("folded", "gc")), "folded"));
            Assert.Equal(["gc"], cache.Load()!.Profile.PaneKinds);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
