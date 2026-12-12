using Bazaar.Server.Agents.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Tests.Agents.Scheduling;

/// <summary>The default tool grant setting: shipped read-only default, operator override, and an explicit empty list.</summary>
public sealed class DefaultToolGrantServiceTests
{
    private static DefaultToolGrantService Service(Dictionary<string, string?> values) =>
        new(null!, new ConfigurationBuilder().AddInMemoryCollection(values).Build(), NullLogger<DefaultToolGrantService>.Instance);

    [Fact]
    public void Without_the_setting_the_shipped_read_only_default_applies()
    {
        Assert.Equal(["ryusei.list", "github.pr_read", "memory_retrieve", "kanban.list_mine"], Service([]).ConfiguredTools());
    }

    [Fact]
    public void The_setting_replaces_the_default()
    {
        var tools = Service(new() { ["Bazaar:Agents:DefaultToolGrants:0"] = "ryusei.list", ["Bazaar:Agents:DefaultToolGrants:1"] = "ryusei.list" }).ConfiguredTools();
        Assert.Equal(["ryusei.list"], tools);
    }

    [Fact]
    public void An_empty_list_turns_defaults_off()
    {
        Assert.Empty(Service(new() { ["Bazaar:Agents:DefaultToolGrants"] = "" }).ConfiguredTools());
    }
}
