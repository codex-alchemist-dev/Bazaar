using Bazaar.Server.Company.Constitution;
using Bazaar.Server.Company.Constitution.Gate;
using Bazaar.Souls.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Tests.Company.Constitution.Gate;

public class ConstitutionWakeGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _agent = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _soul = Guid.Parse("00000000-0000-7000-8000-0000000000b1");

    private sealed class Setting(bool on) : IConstitutionGateSettingReader
    {
        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken) => Task.FromResult(on);
    }

    private sealed class Souls(SoulRef? soul) : ISoulBindings
    {
        public ValueTask<SoulRef?> ResolveAsync(Guid agentId, CancellationToken cancellationToken) => ValueTask.FromResult(soul);

        public ValueTask<bool> IsValidStampAsync(Guid agentId, SoulRef soul1, CancellationToken cancellationToken) => ValueTask.FromResult(true);
    }

    private sealed class Ack(ConstitutionGateDecision decision, bool throws = false) : IConstitutionAckService
    {
        public Guid? Asked { get; private set; }

        public Task<ConstitutionAckOutcome> AcknowledgeAsync(Guid soulId, int soulVersion, string commit, CancellationToken ct) =>
            Task.FromResult(ConstitutionAckOutcome.Recorded);

        public Task<ConstitutionGateDecision> CheckActivationAsync(Guid soulId, CancellationToken ct)
        {
            Asked = soulId;
            return throws ? throw new InvalidOperationException("db down") : Task.FromResult(decision);
        }
    }

    private static ConstitutionWakeGate Gate(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        return new ConstitutionWakeGate(services.BuildServiceProvider(), NullLogger<ConstitutionWakeGate>.Instance);
    }

    private static readonly ConstitutionGateDecision _yes = new(true, ConstitutionGateReason.None, null);

    [Fact]
    public async Task No_setting_reader_means_the_gate_is_off_and_allows()
    {
        var gate = Gate(_ => { });
        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
    }

    [Fact]
    public async Task Setting_off_allows_without_asking_the_ack_service()
    {
        var ack = new Ack(new(false, ConstitutionGateReason.NotAcknowledged, null));
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(false)).AddSingleton<IConstitutionAckService>(ack)
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 1))));

        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
        Assert.Null(ack.Asked);
    }

    [Fact]
    public async Task Souls_missing_degrades_to_allow_and_does_not_throw()
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<IConstitutionAckService>(new Ack(_yes)));

        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
    }

    [Fact]
    public async Task Ack_service_missing_degrades_to_allow()
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 1))));

        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
    }

    [Fact]
    public async Task Ack_service_whose_providers_are_missing_degrades_to_allow()
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 1)))
            .AddSingleton<IConstitutionAckService>(_ => throw new InvalidOperationException("no store")));

        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
    }

    [Fact]
    public async Task An_agent_with_no_soul_is_denied()
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(null))
            .AddSingleton<IConstitutionAckService>(new Ack(_yes)));

        var decision = await gate.CheckAsync(_agent, Ct);
        Assert.False(decision.Allowed);
        Assert.NotNull(decision.Reason);
    }

    [Fact]
    public async Task An_acknowledged_soul_is_allowed_and_the_souls_id_is_what_is_asked()
    {
        var ack = new Ack(_yes);
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 3))).AddSingleton<IConstitutionAckService>(ack));

        Assert.True((await gate.CheckAsync(_agent, Ct)).Allowed);
        Assert.Equal(_soul, ack.Asked);
    }

    [Theory]
    [InlineData(ConstitutionGateReason.NoAcceptedConstitution)]
    [InlineData(ConstitutionGateReason.NotAcknowledged)]
    [InlineData(ConstitutionGateReason.AcknowledgementOutdated)]
    public async Task An_unacknowledged_soul_is_denied_with_a_reason(ConstitutionGateReason reason)
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 1)))
            .AddSingleton<IConstitutionAckService>(new Ack(new(false, reason, null))));

        var decision = await gate.CheckAsync(_agent, Ct);
        Assert.False(decision.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    [Fact]
    public async Task A_store_failure_is_not_swallowed_so_the_wake_loop_denies()
    {
        var gate = Gate(s => s.AddSingleton<IConstitutionGateSettingReader>(new Setting(true))
            .AddSingleton<ISoulBindings>(new Souls(new SoulRef(_soul, 1)))
            .AddSingleton<IConstitutionAckService>(new Ack(_yes, throws: true)));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await gate.CheckAsync(_agent, Ct));
    }

    [Fact]
    public void The_component_registers_the_gate_and_the_setting_defaults_off()
    {
        var services = new ServiceCollection();
        new ConstitutionComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        Assert.Contains(services, d => d.ServiceType == typeof(Bazaar.Server.Agents.Scheduling.IAsyncAgentWakeGate));
        Assert.False((bool)ConstitutionSettings.ActivationGate.Default!);
    }
}
