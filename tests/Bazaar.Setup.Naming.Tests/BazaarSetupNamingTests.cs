using Cdax.Setup;

namespace Bazaar.Setup.Naming.Tests;

public class BazaarSetupNamingTests
{
    [Fact]
    public void Options_carry_the_Bazaar_values()
    {
        var options = BazaarSetupNaming.Options;

        Assert.Equal("Bazaar", options.ModulePrefix);
        Assert.Equal("bazaar-setup.json", options.ConfigFileName);
        Assert.Equal("secret://bazaar/", options.SecretScheme);
        Assert.Equal("BAZAAR__SETUP__", options.EnvironmentPrefix);
        Assert.Equal("bazaar-template-hash/v1", options.TemplateHashHeader);
    }

    [Fact]
    public void Git_template_cache_root_is_the_Bazaar_value()
    {
        Assert.Equal("bazaar-template-cache", BazaarSetupNaming.GitTemplateCacheRoot);
    }

    [Fact]
    public void Options_differ_from_the_neutral_defaults()
    {
        Assert.NotEqual(SetupNamingOptions.Default, BazaarSetupNaming.Options);
    }
}
