using Bazaar.Client.LocalInference.Escalation;
using Bazaar.Client.LocalInference.Guards;

namespace Bazaar.Client.LocalInference.Tests.Escalation;

public class WireEscalationTests
{
    private static EscalationRequest Request() => new(LocalTaskKind.ChipSummary, "private text", 128, "corr-9");

    private sealed class FakeChannel(Func<CoworkerEscalateMessage, CoworkerEscalateReply> reply) : IEscalationChannel
    {
        public List<CoworkerEscalateMessage> Sent { get; } = [];

        public Task<CoworkerEscalateReply> ExchangeAsync(CoworkerEscalateMessage message, CancellationToken ct)
        {
            Sent.Add(message);
            return Task.FromResult(reply(message));
        }
    }

    private sealed class Connectivity(bool online) : IConnectivity
    {
        public bool IsOnline { get; set; } = online;
    }

    [Fact]
    public async Task Transport_sends_a_coworker_escalate_message_and_maps_the_cloud_reply()
    {
        var channel = new FakeChannel(m => new CoworkerEscalateReply(m.CorrelationId, "summary", "cloud", null));
        var reply = await new WireEscalationTransport(channel).SendAsync(Request(), TestContext.Current.CancellationToken);

        var sent = Assert.Single(channel.Sent);
        Assert.Equal("coworker.escalate", sent.Type);
        Assert.Equal("ChipSummary", sent.Kind);
        Assert.Equal("summary", reply.Text);
        Assert.Equal(EscalationTier.Cloud, reply.Tier);
        Assert.Null(reply.Error);
        Assert.True(reply.ServerProduced);
    }

    [Theory]
    [InlineData("other", "cloud", null)]
    [InlineData("corr-9", "npu", null)]
    [InlineData("corr-9", "cloud", "gateway down")]
    public async Task Mismatched_or_failed_replies_become_errors_with_no_text(string correlation, string tier, string? error)
    {
        var channel = new FakeChannel(_ => new CoworkerEscalateReply(correlation, "leak", tier, error));
        var reply = await new WireEscalationTransport(channel).SendAsync(Request(), TestContext.Current.CancellationToken);

        Assert.NotNull(reply.Error);
        Assert.Empty(reply.Text);
    }

    [Fact]
    public void Wire_json_round_trips_and_bad_json_decodes_to_null()
    {
        var json = WireEscalationTransport.Encode(new CoworkerEscalateMessage("c", "ChipSummary", "in", 5));
        Assert.Contains("\"type\":\"coworker.escalate\"", json);
        Assert.NotNull(WireEscalationTransport.DecodeReply("{\"correlationId\":\"c\",\"text\":\"t\",\"tier\":\"cloud\"}"));
        Assert.Null(WireEscalationTransport.DecodeReply("not json"));
    }

    [Theory]
    [InlineData(EscalationMode.Explicit)]
    [InlineData(EscalationMode.Automatic)]
    public async Task Offline_refuses_without_sending_or_queueing(EscalationMode mode)
    {
        var transport = new FakeEscalationTransport();
        var connectivity = new Connectivity(online: false);
        var adapter = new EscalationAdapter(transport, new EscalationOptions { Mode = mode }, connectivity);

        var outcome = await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken);
        Assert.Equal(EscalationRefusalReason.Offline, Assert.IsType<EscalationRefused>(outcome).Reason);

        connectivity.IsOnline = true;
        if (mode == EscalationMode.Explicit)
        {
            // Nothing was queued: a later online call needs a fresh decision.
            Assert.IsType<EscalationPending>(await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken));
        }

        Assert.Equal(0, transport.CallCount);
    }

    [Fact]
    public async Task Going_offline_between_request_and_confirm_refuses_and_drops_the_request()
    {
        var transport = new FakeEscalationTransport();
        var connectivity = new Connectivity(online: true);
        var adapter = new EscalationAdapter(transport, new EscalationOptions(), connectivity);
        var pending = Assert.IsType<EscalationPending>(await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken));

        connectivity.IsOnline = false;
        var offline = await adapter.ConfirmAsync(pending.Decision.Token, TestContext.Current.CancellationToken);
        Assert.Equal(EscalationRefusalReason.Offline, Assert.IsType<EscalationRefused>(offline).Reason);

        connectivity.IsOnline = true;
        var retry = await adapter.ConfirmAsync(pending.Decision.Token, TestContext.Current.CancellationToken);
        Assert.Equal(EscalationRefusalReason.UnknownConfirmation, Assert.IsType<EscalationRefused>(retry).Reason);
        Assert.Equal(0, transport.CallCount);
    }

    [Fact]
    public async Task Off_never_sends_even_when_online()
    {
        var transport = new FakeEscalationTransport();
        var adapter = new EscalationAdapter(transport, new EscalationOptions { Mode = EscalationMode.Off }, new Connectivity(true));
        Assert.IsType<EscalationRefused>(await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken));
        Assert.Equal(0, transport.CallCount);
    }

    [Fact]
    public void Trigger_fires_for_degraded_or_guard_rejected_results_only()
    {
        var report = new GuardReport([], [], []);
        var ok = new LocalTaskResult("t", BackendTier.Cpu, false, TimeSpan.Zero);

        Assert.Null(EscalationTrigger.Evaluate(ok, new GuardedOutput("t", false, false, report)));
        Assert.Null(EscalationTrigger.Evaluate(ok, null));
        Assert.Equal(EscalationTriggerReason.ModelDegraded, EscalationTrigger.Evaluate(ok with { Degraded = true }, null));
        Assert.Equal(EscalationTriggerReason.GuardRejected, EscalationTrigger.Evaluate(ok, new GuardedOutput("in", false, true, report)));
    }
}
