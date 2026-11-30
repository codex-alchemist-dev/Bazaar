using System.Globalization;
using System.Text.Json;
using Bazaar.Server.Mail.ScamBait;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.ScamBait.Tests;

public sealed class BaitProtocolServiceTests
{
    private static readonly DateTimeOffset _ackedAt = DateTimeOffset.Parse("2026-11-30T00:00:00Z", CultureInfo.InvariantCulture);

    private static BaitProtocolGate.ReplyRequest Persona() =>
        new(new MailboxRef("example.org", "persona-01"), IsPersonaMailbox: true, IsAgentMailbox: false,
            OwnerApproved: true, OwnerReason: "reply to a fee request", Signals: new HashSet<BaitProtocolGate.StopSignal>());

    [Fact]
    public async Task Off_means_disabled_and_the_acknowledgement_is_not_even_read()
    {
        var ack = new CountingAck(_ackedAt);
        var service = new BaitProtocolService(new FixedEnabled(false), ack);

        Assert.False(await service.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal(BaitProtocolGate.Verdict.Disabled, await service.EvaluateReplyAsync(Persona(), TestContext.Current.CancellationToken));
        Assert.Equal(0, ack.Reads);
    }

    [Fact]
    public async Task Enabled_without_an_acknowledgement_is_refused()
    {
        var service = new BaitProtocolService(new FixedEnabled(true), new CountingAck(null));

        Assert.False(await service.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal(BaitProtocolGate.Verdict.NotAcknowledged, await service.EvaluateReplyAsync(Persona(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Enabled_and_acknowledged_lets_the_gate_decide()
    {
        var service = new BaitProtocolService(new FixedEnabled(true), new CountingAck(_ackedAt));

        Assert.True(await service.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal(BaitProtocolGate.Verdict.Allowed, await service.EvaluateReplyAsync(Persona(), TestContext.Current.CancellationToken));
        var agentBox = Persona() with { IsAgentMailbox = true };
        Assert.Equal(BaitProtocolGate.Verdict.AgentMailboxForbidden, await service.EvaluateReplyAsync(agentBox, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_composed_default_is_off_and_blocked_until_an_acknowledgement_source_exists()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISettingStore>(new FixedSettingStore(true));
        services.AddBazaarMailScamBait();
        await using var provider = services.BuildServiceProvider();

        var service = provider.GetRequiredService<IBaitProtocolService>();

        Assert.Equal(BaitProtocolGate.Verdict.NotAcknowledged, await service.EvaluateReplyAsync(Persona(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_setting_adapter_reads_the_doc_15_key_with_default_false()
    {
        var off = new SettingStoreBaitEnabledSource(new FixedSettingStore(false));
        var on = new SettingStoreBaitEnabledSource(new FixedSettingStore(true));

        Assert.False(await off.IsEnabledAsync(TestContext.Current.CancellationToken));
        Assert.True(await on.IsEnabledAsync(TestContext.Current.CancellationToken));
        Assert.Equal("security.scam_mail.protocol_enabled", SettingStoreBaitEnabledSource.SettingName);
    }

    private sealed class FixedEnabled(bool value) : IBaitEnabledSource
    {
        public Task<bool> IsEnabledAsync(CancellationToken ct) => Task.FromResult(value);
    }

    private sealed class CountingAck(DateTimeOffset? value) : IBaitAcknowledgementSource
    {
        public int Reads { get; private set; }

        public Task<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(value);
        }
    }

    private sealed class FixedSettingStore(bool value) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult((T)(object)value);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
