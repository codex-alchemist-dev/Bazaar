using System.Text.Json;
using Bazaar.Server.Gc.Write;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Delivery.Tests;

/// <summary>The operator map from mailbox address to agent and inbox GC (doc 22, "Mailbox-to-agent map and the held-mail sweeper").</summary>
public class MailboxMapTests
{
    private static readonly Guid _agent = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid _gc = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MailboxAgentEntry Entry(string address = "ada@bazaar.test", string? agent = null, string? gc = null) =>
        new(address, agent ?? _agent.ToString("D"), gc ?? _gc.ToString("D"));

    private static string? Check(params MailboxAgentEntry[] entries) =>
        DeliverySettings.MailboxAgents.CheckValue(JsonSerializer.SerializeToElement(entries, SettingJson.Options));

    private static FixedSettings MapOf(params MailboxAgentEntry[] entries) =>
        new(new Dictionary<string, object> { [DeliverySettings.MailboxAgentsName] = (IReadOnlyList<MailboxAgentEntry>)entries });

    [Fact]
    public void The_default_is_an_empty_map()
    {
        Assert.Empty(DeliverySettings.MailboxAgents.Default);
        Assert.Null(Check());
    }

    [Fact]
    public void A_well_formed_map_is_accepted() => Assert.Null(Check(Entry(), Entry("grace.h+ops@mail.example.org")));

    [Theory]
    [InlineData("Ada@bazaar.test")]
    [InlineData("ada@Bazaar.test")]
    [InlineData("ada")]
    [InlineData("ada@")]
    [InlineData("@bazaar.test")]
    [InlineData("ada@localhost")]
    [InlineData("ada smith@bazaar.test")]
    [InlineData("")]
    public void An_address_that_is_not_lowercase_local_at_domain_is_rejected(string address) => Assert.NotNull(Check(Entry(address)));

    [Fact]
    public void An_overlong_address_is_rejected() => Assert.NotNull(Check(Entry(new string('a', 70) + "@bazaar.test")));

    [Fact]
    public void A_duplicate_address_is_rejected() => Assert.NotNull(Check(Entry(), Entry(gc: Guid.NewGuid().ToString("D"))));

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("aaaaaaaa00000000000000000000000001")]
    [InlineData("")]
    public void A_malformed_or_empty_id_is_rejected(string id)
    {
        Assert.NotNull(Check(Entry(agent: id)));
        Assert.NotNull(Check(Entry(gc: id)));
    }

    [Fact]
    public void The_entry_count_is_bounded()
    {
        var many = Enumerable.Range(0, DeliverySettings.MaxMapEntries + 1).Select(i => Entry($"u{i}@bazaar.test")).ToArray();
        Assert.NotNull(Check(many));
        Assert.Null(Check(many.Take(DeliverySettings.MaxMapEntries).ToArray()));
    }

    [Fact]
    public void The_map_is_an_operator_install_setting()
    {
        Assert.Equal(SettingRole.Operator, DeliverySettings.MailboxAgents.WhoMayChange);
        Assert.Equal(SettingScope.Install, DeliverySettings.MailboxAgents.Scope);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10081)]
    public void The_sweeper_age_is_bounded(int minutes) => Assert.NotNull(DeliverySettings.SweeperMinAgeMinutes.CheckValue(JsonSerializer.SerializeToElement(minutes)));

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public void The_sweeper_attempt_cap_is_bounded(int attempts) => Assert.NotNull(DeliverySettings.SweeperMaxAttempts.CheckValue(JsonSerializer.SerializeToElement(attempts)));

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void The_sweeper_batch_is_bounded(int batch) => Assert.NotNull(DeliverySettings.SweeperBatchSize.CheckValue(JsonSerializer.SerializeToElement(batch)));

    [Theory]
    [InlineData(4)]
    [InlineData(3601)]
    public void The_sweeper_interval_is_bounded(int seconds) => Assert.NotNull(DeliverySettings.SweeperIntervalSeconds.CheckValue(JsonSerializer.SerializeToElement(seconds)));

    [Fact]
    public void Every_key_is_registered_by_the_contribution_under_a_unique_name()
    {
        var names = new DeliverySettingContribution().Settings.Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(DeliverySettings.MailboxAgentsName, names);
    }

    [Fact]
    public async Task The_router_answers_the_route_the_map_names_for_the_address()
    {
        var router = new SettingsMailInboxRouter(MapOf(Entry("ada@bazaar.test")));

        var route = await router.ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), null, new MailboxRef("Bazaar.Test", "ADA")), Ct);

        Assert.Equal(new MailInboxRoute(_agent, _gc), route);
    }

    [Fact]
    public async Task An_unmapped_address_and_the_empty_default_have_no_route()
    {
        var empty = new SettingsMailInboxRouter(new FixedSettings());
        var other = new SettingsMailInboxRouter(MapOf(Entry("ada@bazaar.test")));
        var box = new DeliveryMailbox(Guid.NewGuid(), null, new MailboxRef("bazaar.test", "bob"));

        Assert.Null(await empty.ResolveAsync(box, Ct));
        Assert.Null(await other.ResolveAsync(box, Ct));
    }

    [Fact]
    public async Task The_fallback_router_tries_the_second_only_when_the_first_has_no_route()
    {
        var first = new MailInboxRoute(Guid.NewGuid(), Guid.NewGuid());
        var second = new MailInboxRoute(Guid.NewGuid(), Guid.NewGuid());
        var box = new DeliveryMailbox(Guid.NewGuid(), null, Samples.Box);

        Assert.Equal(first, await new FallbackMailInboxRouter(new FakeRouter(first), new FakeRouter(second)).ResolveAsync(box, Ct));
        Assert.Equal(second, await new FallbackMailInboxRouter(new FakeRouter(null), new FakeRouter(second)).ResolveAsync(box, Ct));
    }

    [Fact]
    public async Task Composition_routes_by_the_map_and_falls_back_to_the_soul_directory_for_other_addresses()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISettingStore>(MapOf(Entry(Samples.Box.Address)));
        services.AddSingleton<IMailboxAgentDirectory>(new FakeDirectory(Guid.NewGuid()));
        services.AddSingleton<IGcProvisioner>(new FakeProvisioner { Existing = Guid.NewGuid() });
        using var provider = services.BuildServiceProvider();

        var router = MailDeliveryServiceCollectionExtensions.BuildRouter(provider);

        Assert.IsType<FallbackMailInboxRouter>(router);
        var mapped = await router.ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), Guid.NewGuid(), Samples.Box), Ct);
        Assert.Equal(new MailInboxRoute(_agent, _gc), mapped);
        var viaSoul = await router.ResolveAsync(new DeliveryMailbox(Guid.NewGuid(), Guid.NewGuid(), new MailboxRef("bazaar.test", "other")), Ct);
        Assert.NotNull(viaSoul);
        Assert.NotEqual(_agent, viaSoul.AgentId);
    }

    [Fact]
    public void Composition_with_nothing_has_no_router_and_an_explicit_router_wins()
    {
        using var none = new ServiceCollection().BuildServiceProvider();
        Assert.Null(MailDeliveryServiceCollectionExtensions.BuildRouter(none));

        var explicitRouter = new FakeRouter(null);
        var services = new ServiceCollection();
        services.AddSingleton<ISettingStore>(new FixedSettings());
        services.AddSingleton<IMailInboxRouter>(explicitRouter);
        using var provider = services.BuildServiceProvider();
        Assert.Same(explicitRouter, MailDeliveryServiceCollectionExtensions.BuildRouter(provider));
    }
}
