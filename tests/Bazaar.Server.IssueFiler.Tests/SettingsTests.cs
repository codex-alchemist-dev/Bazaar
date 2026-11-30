using System.Text.Json;
using Cdax.Settings;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Tests;

public class SettingsTests
{
    [Fact]
    public void Every_key_is_install_scope_and_the_defaults_file_nothing()
    {
        Assert.All(IssueFilerSettings.All, k => Assert.Equal(SettingScope.Install, k.Scope));
        Assert.False(IssueFilerSettings.Enabled.Default);
        Assert.Equal(ConsentMode.Off, IssueFilerSettings.DefaultMode.Default);
        Assert.Equal(string.Empty, IssueFilerSettings.GitHubDestination.Default);
        Assert.Equal(IssueFilerSettings.All.Count, IssueFilerSettings.All.Select(k => k.Name).Distinct().Count());
    }

    [Fact]
    public void Ranges_and_the_repository_shape_are_enforced()
    {
        Assert.NotNull(IssueFilerSettings.IssuesPerDay.CheckValue(JsonElement.Parse("201")));
        Assert.Null(IssueFilerSettings.IssuesPerDay.CheckValue(JsonElement.Parse("200")));
        Assert.NotNull(IssueFilerSettings.GitHubDestination.CheckValue(JsonElement.Parse("\"../x\"")));
        Assert.Null(IssueFilerSettings.GitHubDestination.CheckValue(JsonElement.Parse("\"acme/repo\"")));
        Assert.NotNull(IssueFilerSettings.GitHubInstallationId.CheckValue(JsonElement.Parse("\"-5\"")));
    }

    [Fact]
    public async Task The_refresher_copies_store_values_into_the_options_and_keeps_the_last_good_value_on_a_bad_read()
    {
        var options = new IssueFilerOptions { IssuesPerDay = 20 };
        var store = new Store();
        store.Values[IssueFilerSettings.Enabled.Name] = true;
        store.Values[IssueFilerSettings.GitHubDestination.Name] = "acme/repo";
        store.Values[IssueFilerSettings.GitHubInstallationId.Name] = "42";
        store.Values[IssueFilerSettings.DefaultMode.Name] = ConsentMode.Ask;
        store.Throws.Add(IssueFilerSettings.IssuesPerDay.Name);

        await new IssueFilerSettingsRefresher(store, Options.Create(options)).RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(options.Enabled);
        Assert.Equal("acme/repo", options.Destination);
        Assert.Equal(42, options.GitHubInstallationId);
        Assert.Equal(ConsentMode.Ask, options.DefaultMode);
        Assert.Equal(20, options.IssuesPerDay);
    }

    private sealed class Store : ISettingStore
    {
        public Dictionary<string, object> Values { get; } = [];
        public HashSet<string> Throws { get; } = [];

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (Throws.Contains(key.Name))
            {
                throw new InvalidSettingValueException(key.Name, "bad");
            }

            return Task.FromResult(Values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
