using Bazaar.Constellation.Rendering.Core;

namespace Bazaar.Constellation.Rendering.Tests;

public class NightSkyAdapterTests
{
    [Fact]
    public void Default_theme_of_the_adapter_is_the_night_sky()
    {
        Assert.Same(NightSkyTheme.Default, ConstellationNodeStyles.DefaultTheme);
    }
}
