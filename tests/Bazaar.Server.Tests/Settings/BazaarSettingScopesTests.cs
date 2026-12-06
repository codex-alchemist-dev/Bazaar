using Bazaar.Server.Settings;
using Cdax.Settings;
using Xunit;

namespace Bazaar.Server.Tests.Settings;

public sealed class BazaarSettingScopesTests
{
    [Fact]
    public void Catalogue_keeps_the_resolution_order_of_the_old_enum()
    {
        Assert.Equal(
            ["install", "project", "agent", "tenant", "user"],
            BazaarSettingScopes.Catalogue.Levels.Select(l => l.Name));
        Assert.True(BazaarSettingScopes.Catalogue.Specificity(BazaarSettingScopes.Agent) > BazaarSettingScopes.Catalogue.Specificity(BazaarSettingScopes.Project));
    }

    [Fact]
    public void Persisted_scope_names_match_the_stored_text()
    {
        Assert.Equal("agent", BazaarSettingScopes.Agent.ToString());
        Assert.Equal("project", BazaarSettingScopes.Project.ToString());
    }

    [Fact]
    public void Parsed_names_equal_the_catalogue_values()
    {
        Assert.Equal(BazaarSettingScopes.Agent, SettingScope.Parse(BazaarSettingScopes.AgentName));
        Assert.Equal(BazaarSettingScopes.Project, SettingScope.Parse(BazaarSettingScopes.ProjectName));
    }

    [Fact]
    public void Feature_definitions_use_registered_scopes()
    {
        Assert.All(BuiltInSettingRegistries.Known.Definitions, d => Assert.True(BazaarSettingScopes.Catalogue.Contains(d.Scope)));
    }
}
