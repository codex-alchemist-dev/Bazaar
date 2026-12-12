using Bazaar.Approvals;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Tools;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Skills.Tests;

public sealed class SkillsComponentTests
{
    private static ServiceProvider Build(Dictionary<string, string?> config)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOwnerSignatureVerifier, FakeVerifier>();
        new SkillsComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_manifest_is_an_optional_feature_module()
    {
        var m = SkillsComponent.ManifestDefinition;

        Assert.Equal("skills", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.Empty(m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void With_a_vault_the_module_registers_the_tool_its_policy_entry_and_the_index_source()
    {
        using var provider = Build(new() { ["Skills:VaultRepoPath"] = Path.GetTempPath() });

        var registration = Assert.Single(provider.GetServices<ToolRegistration>());
        Assert.Equal("skills.load", registration.Name);
        Assert.IsAssignableFrom<IContextualTool>(registration.Tool);
        Assert.Contains(provider.GetServices<Bazaar.Server.Security.Policy.ToolCapability>(), c => c.Name == "skills.load" && c.Class == Bazaar.Server.Security.Policy.CapabilityClass.Read);
        Assert.Contains(provider.GetServices<Bazaar.Contracts.Gateway.ModelToolDefinition>(), d => d.Name == "skills.load");
        Assert.IsType<SkillsContextSource>(Assert.Single(provider.GetServices<IContextSource>()));
    }

    [Fact]
    public void Without_a_vault_path_nothing_is_offered_to_agents()
    {
        using var provider = Build([]);

        Assert.Empty(provider.GetServices<ToolRegistration>());
        Assert.Empty(provider.GetServices<IContextSource>());
    }

    [Fact]
    public async Task With_no_database_the_module_degrades_nothing_is_visible_and_writes_are_refused()
    {
        var root = Path.Combine(Path.GetTempPath(), "bazaar-skills-nodb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "skills", "alpha"));
        await File.WriteAllTextAsync(Path.Combine(root, "skills", "alpha", "SKILL.md"), "# A", TestContext.Current.CancellationToken);
        try
        {
            using var provider = Build(new() { ["Skills:VaultRepoPath"] = root });
            var service = provider.GetRequiredService<SkillService>();
            var ct = TestContext.Current.CancellationToken;

            Assert.IsType<UnavailableSkillStore>(provider.GetRequiredService<ISkillStore>());
            Assert.Empty(await service.IndexForAsync(Guid.NewGuid(), ct));
            Assert.Equal(SkillLoadOutcome.NotGranted, (await service.LoadAsync(Guid.NewGuid(), "alpha", ct)).Outcome);
            await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => service.RegisterAsync("alpha", SkillSourceTrust.Owner, "o", ct));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Without_the_approvals_module_no_skill_can_be_approved()
    {
        var services = new ServiceCollection();
        new SkillsComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Skills:VaultRepoPath"] = Path.GetTempPath() }).Build());
        services.Replace(ServiceDescriptor.Singleton<ISkillStore, InMemorySkillStore>());
        using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<SkillService>();
        var store = provider.GetRequiredService<ISkillStore>();
        await store.AddVersionAsync(new SkillVersion("alpha", new string('a', 64), 1, SkillSourceTrust.Owner, SkillState.Quarantined, null, null, null, DateTimeOffset.UtcNow), "o", TestContext.Current.CancellationToken);
        await service.ReviewAsync("alpha", new string('a', 64), "o", TestContext.Current.CancellationToken);

        var outcome = await service.ApproveAsync("alpha", new string('a', 64), SkillsFixture.PayloadFor("alpha", new string('a', 64)), FakeVerifier.Good, TestContext.Current.CancellationToken);

        Assert.Equal(SkillActionOutcome.SignatureRefused, outcome);
    }

    [Fact]
    public void The_tool_is_never_concurrency_safe_so_calls_run_one_at_a_time_in_order()
    {
        using var provider = Build(new() { ["Skills:VaultRepoPath"] = Path.GetTempPath() });

        Assert.False(provider.GetServices<ToolRegistration>().Single().ConcurrencySafe);
    }

    [Fact]
    public void The_module_registers_only_the_settings_keys_it_reads()
    {
        var keys = SkillsSettings.All.Select(s => s.Name).Order().ToArray();

        Assert.Equal(["skills.allow_agent_authored", "skills.enabled", "skills.index_max_entries", "skills.max_file_bytes", "skills.max_files", "skills.max_skill_bytes"], keys);
        Assert.Equal("false", SkillsSettings.AllowAgentAuthored.DefaultValueJson);
    }
}
