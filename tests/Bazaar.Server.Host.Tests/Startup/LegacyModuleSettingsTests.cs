using Bazaar.Server.Host.Startup;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests.Startup;

public sealed class LegacyModuleSettingsTests
{
    [Fact]
    public void A_legacy_key_is_copied_to_the_kernel_key_when_the_new_one_is_absent()
    {
        var configuration = new ConfigurationManager();
        configuration["Bazaar:Components:anthropic-direct:Enabled"] = "false";

        LegacyModuleSettings.Apply(configuration);

        Assert.Equal("false", configuration["Cdax:Modules:anthropic-direct:Enabled"]);
    }

    [Fact]
    public void An_explicit_new_key_wins_over_the_legacy_key()
    {
        var configuration = new ConfigurationManager();
        configuration["Bazaar:Components:anthropic-direct:Enabled"] = "false";
        configuration["Cdax:Modules:anthropic-direct:Enabled"] = "true";

        LegacyModuleSettings.Apply(configuration);

        Assert.Equal("true", configuration["Cdax:Modules:anthropic-direct:Enabled"]);
    }

    [Fact]
    public void A_renamed_id_reads_the_setting_of_the_id_it_had()
    {
        var configuration = new ConfigurationManager();
        configuration["Bazaar:Components:ryusei-schedule:Enabled"] = "false";

        LegacyModuleSettings.Apply(configuration);

        Assert.Equal("false", configuration["Cdax:Modules:ryusei:Enabled"]);
    }

    [Fact]
    public void Nothing_is_written_when_no_legacy_key_exists()
    {
        var configuration = new ConfigurationManager();

        LegacyModuleSettings.Apply(configuration);

        Assert.Null(configuration["Cdax:Modules:ryusei:Enabled"]);
    }

    [Fact]
    public void Ryusei_keeps_the_old_enablement_key_working()
    {
        // The kernel reads only Cdax:Modules. The host maps the legacy key first, so the renamed id reads it.
        var configuration = new ConfigurationManager();
        configuration["Bazaar:Components:ryusei-schedule:Enabled"] = "false";

        LegacyModuleSettings.Apply(configuration);

        Assert.False(CdaxModuleRegistration.IsEnabled(configuration, "ryusei"));
    }
}

