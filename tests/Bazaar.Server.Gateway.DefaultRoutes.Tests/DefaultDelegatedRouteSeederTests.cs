using Bazaar.Server.Gateway.Policy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Gateway.DefaultRoutes.Tests;

public sealed class DefaultDelegatedRouteSeederTests
{
    private sealed class FreeLlmApiProvider : IDelegatedRouteProvider
    {
        public string ProviderId => "freellmapi";
    }

    private sealed class FakePresets(params DelegatedRoutePreset[] presets) : IDelegatedRoutePresetSource
    {
        public IReadOnlyList<DelegatedRoutePreset> GetDelegatedPresets() => presets;
    }

    private sealed class FakeWhitelist(params string[] entries) : IDelegatedWhitelistSource
    {
        public Task<IReadOnlyList<string>> GetAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(entries);
    }

    private sealed class FakeStore : IDelegatedRouteStore
    {
        public Dictionary<string, (IReadOnlyList<ModelRef> Members, IReadOnlyList<string> Expected)> Rows { get; } = new(StringComparer.Ordinal);

        public Task<bool> ExistsAsync(string routeId, CancellationToken cancellationToken) => Task.FromResult(Rows.ContainsKey(routeId));

        public Task InsertAsync(string routeId, IReadOnlyList<ModelRef> members, IReadOnlyList<string> expectedSet, CancellationToken cancellationToken)
        {
            Rows[routeId] = (members, expectedSet);
            return Task.CompletedTask;
        }
    }

    private static readonly DelegatedRoutePreset[] _roster =
    [
        new("charles-boilerplate", "custom/cheap-code", ["anthropic-direct:claude-haiku-5-5", "freellmapi:deepseek-v4-flash"]),
        new("junior-specialist", "custom/cheap-code", ["anthropic-direct:claude-haiku-5-5", "freellmapi:deepseek-v4-flash"]),
    ];

    private static DefaultDelegatedRouteSeeder Seeder(FakeStore store, bool installed, IDelegatedWhitelistSource? whitelist = null, IDelegatedRoutePresetSource? presets = null) =>
        new(installed ? [new FreeLlmApiProvider()] : [], presets ?? new FakePresets(_roster), whitelist ?? new FakeWhitelist(), store, NullLogger<DefaultDelegatedRouteSeeder>.Instance);

    [Fact]
    public async Task Seeds_the_custom_route_when_FreeLLMAPI_is_installed()
    {
        var store = new FakeStore();

        var written = await Seeder(store, installed: true).SeedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["custom/cheap-code"], written);
        var row = Assert.Single(store.Rows);
        Assert.Equal([new ModelRef("freellmapi", "deepseek-v4-flash")], row.Value.Members);
        Assert.Equal(["freellmapi:deepseek-v4-flash"], row.Value.Expected);
    }

    [Fact]
    public async Task Seeds_nothing_when_FreeLLMAPI_is_not_installed()
    {
        var store = new FakeStore();

        var written = await Seeder(store, installed: false).SeedAsync(TestContext.Current.CancellationToken);

        Assert.Empty(written);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task Never_writes_an_auto_route_or_an_auto_member()
    {
        var store = new FakeStore();
        var presets = new FakePresets(
            new DelegatedRoutePreset("a", "auto/cheap", ["freellmapi:deepseek-v4-flash"]),
            new DelegatedRoutePreset("b", "custom/*", ["freellmapi:deepseek-v4-flash"]),
            new DelegatedRoutePreset("c", "custom/cheap-code", ["freellmapi:auto", "freellmapi:auto/cheap", "freellmapi:*", "freellmapi:deepseek-v4-flash"]));

        _ = await Seeder(store, installed: true, presets: presets).SeedAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(store.Rows);
        Assert.Equal("custom/cheap-code", row.Key);
        Assert.Equal(["freellmapi:deepseek-v4-flash"], row.Value.Expected);
        Assert.DoesNotContain(store.Rows.Keys, id => id.StartsWith("auto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_run_changes_nothing()
    {
        var store = new FakeStore();
        var seeder = Seeder(store, installed: true);

        _ = await seeder.SeedAsync(TestContext.Current.CancellationToken);
        var second = await seeder.SeedAsync(TestContext.Current.CancellationToken);

        Assert.Empty(second);
        Assert.Single(store.Rows);
    }

    [Fact]
    public async Task An_existing_route_row_is_never_overwritten()
    {
        var store = new FakeStore();
        var edited = (Members: (IReadOnlyList<ModelRef>)[new ModelRef("freellmapi", "operator-model")], Expected: (IReadOnlyList<string>)["freellmapi:operator-model"]);
        store.Rows["custom/cheap-code"] = edited;

        var written = await Seeder(store, installed: true).SeedAsync(TestContext.Current.CancellationToken);

        Assert.Empty(written);
        Assert.Equal(edited, store.Rows["custom/cheap-code"]);
    }

    [Fact]
    public async Task The_operator_whitelist_replaces_the_roster_and_keeps_only_installed_provider_models()
    {
        var store = new FakeStore();
        var whitelist = new FakeWhitelist("freellmapi:gemini-flash", "freellmapi:qwen-coder", "anthropic-direct:claude-haiku-5-5");

        _ = await Seeder(store, installed: true, whitelist).SeedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["freellmapi:gemini-flash", "freellmapi:qwen-coder"], store.Rows["custom/cheap-code"].Expected);
    }

    [Fact]
    public async Task A_route_with_no_model_of_an_installed_provider_is_not_seeded()
    {
        var store = new FakeStore();
        var presets = new FakePresets(new DelegatedRoutePreset("x", "custom/cheap-code", ["anthropic-direct:claude-haiku-5-5"]));

        var written = await Seeder(store, installed: true, presets: presets).SeedAsync(TestContext.Current.CancellationToken);

        Assert.Empty(written);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public void The_shipped_roster_routes_Charles_and_the_junior_through_one_custom_route()
    {
        var presets = new RosterDelegatedRoutePresetSource().GetDelegatedPresets();

        Assert.Contains(presets, p => p.PresetId == "charles-boilerplate" && p.Route == "custom/cheap-code");
        Assert.Contains(presets, p => p.PresetId == "junior-specialist" && p.Route == "custom/cheap-code");
        Assert.All(presets, p => Assert.True(RouteNames.IsDelegated(p.Route)));
    }

    [Fact]
    public async Task The_shipped_roster_seeds_a_route_the_gateway_accepts()
    {
        var store = new FakeStore();

        _ = await Seeder(store, installed: true, presets: new RosterDelegatedRoutePresetSource()).SeedAsync(TestContext.Current.CancellationToken);

        var id = Assert.Single(store.Rows).Key;
        Assert.True(RouteNames.IsValid(id));
        Assert.True(RouteNames.IsDelegated(id));
    }
}
