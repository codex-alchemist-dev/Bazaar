using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.LocalInference.Escalation;
using Bazaar.Client.LocalInference.Wire;
using Bazaar.Contracts.Coworker;
using Bazaar.Contracts.Wire;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Client.LocalInference.Wire.Tests;

public class WireEscalationChannelTests
{
    private sealed class FakeRequester(Func<string, object, object> answer) : IWireRequester
    {
        public List<(string Type, object Payload)> Calls { get; } = [];

        public Task<TResponse> RequestAsync<TRequest, TResponse>(string type, TRequest payload, CancellationToken cancellationToken = default)
        {
            Calls.Add((type, payload!));
            return Task.FromResult((TResponse)answer(type, payload!));
        }
    }

    private sealed class Online(bool value) : IConnectivity
    {
        public bool IsOnline => value;
    }

    private static EscalationRequest Request() => new(LocalTaskKind.ChipSummary, "private", 64, "c-1");

    [Fact]
    public async Task Request_goes_out_as_coworker_escalate_and_the_cloud_reply_comes_back_server_labelled()
    {
        var requester = new FakeRequester((_, p) => new CoworkerEscalateResult(((CoworkerEscalateRequest)p).CorrelationId, "done", "cloud"));
        var adapter = new EscalationAdapter(new WireEscalationTransport(new WireEscalationChannel(requester)),
            new EscalationOptions { Mode = EscalationMode.Automatic }, new Online(true));

        var sent = Assert.IsType<EscalationSent>(await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken));

        Assert.Equal("done", sent.Reply.Text);
        Assert.True(sent.Reply.ServerProduced);
        var call = Assert.Single(requester.Calls);
        Assert.Equal("coworker.escalate", call.Type);
        Assert.Equal("ChipSummary", ((CoworkerEscalateRequest)call.Payload).Kind);
    }

    [Fact]
    public async Task Offline_sends_nothing()
    {
        var requester = new FakeRequester((_, _) => throw new InvalidOperationException("must not be called"));
        var adapter = new EscalationAdapter(new WireEscalationTransport(new WireEscalationChannel(requester)),
            new EscalationOptions { Mode = EscalationMode.Automatic }, new Online(false));

        var outcome = await adapter.RequestAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(EscalationRefusalReason.Offline, Assert.IsType<EscalationRefused>(outcome).Reason);
        Assert.Empty(requester.Calls);
    }

    [Fact]
    public async Task Server_error_result_is_an_error_without_text()
    {
        var requester = new FakeRequester((_, p) => new CoworkerEscalateResult(((CoworkerEscalateRequest)p).CorrelationId, "", "cloud", "gateway unavailable"));
        var reply = await new WireEscalationTransport(new WireEscalationChannel(requester)).SendAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal("gateway unavailable", reply.Error);
        Assert.Empty(reply.Text);
    }

    [Fact]
    public void Registration_builds_an_adapter_from_a_requester_and_connectivity()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWireRequester>(new FakeRequester((_, _) => throw new InvalidOperationException()));
        services.AddSingleton<IConnectivity>(new Online(true));
        services.AddBazaarLocalInferenceWire();

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<EscalationAdapter>());
    }

    [Fact]
    public void Wire_type_is_registered_for_json()
    {
        Assert.Equal("coworker.escalate", WireTypes.CoworkerEscalate);
        var json = System.Text.Json.JsonSerializer.Serialize(new CoworkerEscalateRequest("c", "k", "i", 1), WireJsonContext.Default.CoworkerEscalateRequest);
        Assert.Contains("correlationId", json);
    }
}
