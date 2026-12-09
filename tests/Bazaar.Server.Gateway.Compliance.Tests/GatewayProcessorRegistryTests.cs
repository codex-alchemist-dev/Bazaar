using Bazaar.Server.Compliance;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Compliance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Gateway.Compliance.Tests;

public sealed class GatewayProcessorRegistryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModelAdapterRegistration Reg(string wire) => new(wire, _ => throw new InvalidOperationException("never built here"));

    [Fact]
    public void No_registrations_means_not_configured_and_an_empty_list()
    {
        var registry = new GatewayProcessorRegistry([]);

        Assert.False(registry.IsConfigured);
        Assert.Empty(registry.Processors);
    }

    [Fact]
    public void The_list_comes_from_the_registered_adapters_sorted_and_deduplicated()
    {
        var registry = new GatewayProcessorRegistry([Reg("openai_chat"), Reg("anthropic_messages"), Reg("openai_chat"), Reg("custom_wire")]);

        Assert.True(registry.IsConfigured);
        Assert.Equal(["Anthropic Messages endpoints", "OpenAI-compatible chat endpoints", "custom_wire"], registry.Processors.Select(p => p.Name).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(3, registry.Processors.Count);
        Assert.All(registry.Processors, p =>
        {
            Assert.Equal([GatewayProcessorRegistry.PromptCategory], p.Categories);
            Assert.False(string.IsNullOrWhiteSpace(p.Purpose));
        });
    }

    [Fact]
    public void A_disabled_component_registers_nothing_so_it_is_not_listed()
    {
        var registry = new GatewayProcessorRegistry([Reg("gemini_generate_content")]);

        Assert.DoesNotContain(registry.Processors, p => p.Name.Contains("Anthropic", StringComparison.Ordinal));
        Assert.Equal("Gemini generateContent endpoints", Assert.Single(registry.Processors).Name);
    }

    [Fact]
    public void Entries_hold_no_endpoints_keys_or_urls()
    {
        var registry = new GatewayProcessorRegistry([Reg("openai_chat"), Reg("claude_code_cli")]);

        foreach (var p in registry.Processors)
        {
            var text = p.Name + p.Purpose + string.Join(' ', p.Categories);
            Assert.DoesNotContain("http", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_category_is_a_retention_category_id()
    {
        Assert.Equal("gc_log", GatewayProcessorRegistry.PromptCategory);
        Assert.Contains(GatewayProcessorRegistry.PromptCategory, Bazaar.Server.Retention.RetentionPolicyTable.NeverPurged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_component_replaces_the_empty_default_in_either_composition_order(bool gatewayFirst)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();
        services.AddSingleton(Reg("openai_chat"));
        if (gatewayFirst)
            new GatewayComplianceComponent().AddServices(services, config);
        new ComplianceComponent().AddServices(services, config);
        if (!gatewayFirst)
            new GatewayComplianceComponent().AddServices(services, config);
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IProcessorRegistry>();

        Assert.IsType<GatewayProcessorRegistry>(registry);
        Assert.True(registry.IsConfigured);
    }

    [Fact]
    public void Without_the_module_the_default_stays_not_configured()
    {
        var services = new ServiceCollection();
        new ComplianceComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<IProcessorRegistry>().IsConfigured);
    }

    [Fact]
    public async Task A_report_lists_the_processors_and_does_not_mark_them_missing()
    {
        var generator = new ComplianceReportGenerator(processors: new GatewayProcessorRegistry([Reg("openai_chat")]));
        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

        var report = await generator.GenerateAsync("gdpr-ropa", from, from.AddDays(30), Ct);

        Assert.NotNull(report);
        Assert.DoesNotContain("processor-registry", report.MissingSources);
        Assert.Contains(report.Sections.SelectMany(s => s.Rows), r => r[0] == "OpenAI-compatible chat endpoints" && r[2] == "gc_log");
    }
}
