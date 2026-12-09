using Bazaar.Server.Agents.Recovery;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Jobs;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 03 "Background jobs" and doc 06 "Concurrency and recovery" (settings rows PROPOSED 2026-12-09): the agent lease, the job lease and the
/// recovery job interval are operator settings with safe defaults, and the <c>agent.lease_recovery</c> job is registered.
/// </summary>
public sealed class LeaseSettingsTests
{
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();

    [Fact]
    public void Shipped_defaults_are_two_minutes_for_an_agent_lease_and_five_for_a_job_lease()
    {
        var services = new ServiceCollection();
        new AgentTurnsComponent().AddServices(services, Config());
        new JobsComponent().AddServices(services, Config());
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromMinutes(2), provider.GetRequiredService<TurnRunnerOptions>().LeaseDuration);
        Assert.Equal(TimeSpan.FromMinutes(5), provider.GetRequiredService<JobPollerOptions>().LeaseDuration);
    }

    [Fact]
    public void The_operator_sets_both_lease_lengths_in_seconds()
    {
        var config = Config(("Bazaar:Turns:LeaseSeconds", "45"), ("Bazaar:Jobs:LeaseSeconds", "90"));
        var services = new ServiceCollection();
        new AgentTurnsComponent().AddServices(services, config);
        new JobsComponent().AddServices(services, config);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromSeconds(45), provider.GetRequiredService<TurnRunnerOptions>().LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(90), provider.GetRequiredService<JobPollerOptions>().LeaseDuration);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("-30")]
    [InlineData("soon")]
    public void A_lease_below_the_floor_or_not_a_number_is_refused_at_start(string value)
    {
        Assert.Throws<InvalidOperationException>(() => new AgentTurnsComponent().AddServices(new ServiceCollection(), Config(("Bazaar:Turns:LeaseSeconds", value))));
        Assert.Throws<InvalidOperationException>(() => new JobsComponent().AddServices(new ServiceCollection(), Config(("Bazaar:Jobs:LeaseSeconds", value))));
    }

    [Fact]
    public void The_lease_recovery_job_is_registered_with_its_handler_and_a_thirty_second_cadence()
    {
        var services = new ServiceCollection();
        services.AddBazaarRecoveryHook(Config());

        using var provider = services.BuildServiceProvider();
        var job = Assert.Single(provider.GetServices<RecurringJob>(), j => j.Kind == AgentLeaseRecoveryHandler.JobKind);
        Assert.Equal(TimeSpan.FromSeconds(30), job.Interval);
        Assert.Contains(services, d => d.ServiceType == typeof(IJobHandler));
    }

    [Fact]
    public void The_recovery_cadence_is_an_operator_setting_and_cannot_be_faster_than_five_seconds()
    {
        var services = new ServiceCollection();
        services.AddBazaarRecoveryHook(Config(("Bazaar:RecoveryHook:SweepInterval", "00:00:10")));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromSeconds(10), provider.GetServices<RecurringJob>().Single(j => j.Kind == AgentLeaseRecoveryHandler.JobKind).Interval);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddBazaarRecoveryHook(Config(("Bazaar:RecoveryHook:SweepInterval", "00:00:02"))));
    }
}
