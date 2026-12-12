using Bazaar.Server.VmTransport.ProcessGuest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmTransport.ProcessGuest.Tests;

public sealed class ProcessGuestOptionsTests
{
    private static readonly Guid _agent = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid _vm = new("22222222-2222-4222-8222-222222222222");

    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>("Vms:ProcessGuest:" + p.Key, p.Value))).Build();

    private static (string, string)[] Full(string enabled = "true", string ack = "true") =>
    [
        ("Enabled", enabled), ("AcknowledgeNoIsolation", ack), ("AgentCommand", "/opt/agent/Bazaar.Guest.Agent.dll"),
        ("Guests:0:AgentId", _agent.ToString()), ("Guests:0:VmId", _vm.ToString()),
    ];

    [Fact]
    public void Nothing_configured_is_off()
    {
        var options = ProcessGuestOptions.From(Config());

        Assert.False(options.IsActive);
        Assert.Empty(options.Guests);
    }

    [Fact]
    public void Enabled_and_acknowledged_with_a_command_and_a_guest_is_active()
    {
        var options = ProcessGuestOptions.From(Config(Full()));

        Assert.True(options.IsActive);
        Assert.Equal(new ProcessGuestEntry(_agent, _vm), Assert.Single(options.Guests));
    }

    [Theory]
    [InlineData("false", "true")]
    [InlineData("true", "false")]
    [InlineData("true", "")]
    public void Without_both_switches_it_is_not_active(string enabled, string ack)
    {
        Assert.False(ProcessGuestOptions.From(Config(Full(enabled, ack))).IsActive);
    }

    [Fact]
    public void A_relative_agent_path_is_refused_naming_the_key()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProcessGuestOptions.From(Config(("Enabled", "true"), ("AgentCommand", "agent/Bazaar.Guest.Agent.dll"))));

        Assert.Contains("Vms:ProcessGuest:AgentCommand", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AgentId")]
    [InlineData("VmId")]
    public void A_guest_with_a_bad_id_is_refused_naming_the_key(string field)
    {
        var pairs = Full().Where(p => !p.Item1.EndsWith(field, StringComparison.Ordinal)).Append(($"Guests:0:{field}", "not-a-guid")).ToArray();

        var ex = Assert.Throws<InvalidOperationException>(() => ProcessGuestOptions.From(Config(pairs)));

        Assert.Contains($"Guests:0:{field}", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_component_registers_no_guest_service_unless_acknowledged()
    {
        var services = new ServiceCollection();
        new ProcessGuestComponent().AddServices(services, Config(Full(ack: "false")));

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ProcessGuestOptions));
        // The only hosted service is the notice that says why nothing runs.
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void The_component_registers_nothing_when_off()
    {
        var services = new ServiceCollection();
        new ProcessGuestComponent().AddServices(services, Config());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ProcessGuestOptions));
    }

    [Fact]
    public void Provision_on_hire_makes_it_active_with_no_configured_guests_and_is_off_by_default()
    {
        var withoutGuests = new[] { ("Enabled", "true"), ("AcknowledgeNoIsolation", "true"), ("AgentCommand", "/opt/agent/Bazaar.Guest.Agent.dll") };

        Assert.False(ProcessGuestOptions.From(Config(withoutGuests)).IsActive);
        var options = ProcessGuestOptions.From(Config([.. withoutGuests, ("ProvisionOnHire", "true")]));
        Assert.True(options.IsActive);
        Assert.True(options.ProvisionOnHire);
        Assert.False(ProcessGuestOptions.From(Config(Full())).ProvisionOnHire);
    }
}
