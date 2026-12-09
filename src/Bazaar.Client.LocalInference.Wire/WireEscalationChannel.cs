using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.LocalInference.Escalation;
using Bazaar.Contracts.Coworker;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.LocalInference.Wire;

/// <summary>
/// <see cref="IEscalationChannel"/> over the client's request call (doc 02, <c>coworker.escalate</c>, PROPOSED). One request,
/// one reply, no retry and no queue. A server error becomes a reply with a safe message and no text.
/// </summary>
public sealed class WireEscalationChannel(IWireRequester requester) : IEscalationChannel
{
    public async Task<CoworkerEscalateReply> ExchangeAsync(CoworkerEscalateMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            var result = await requester.RequestAsync<CoworkerEscalateRequest, CoworkerEscalateResult>(
                WireTypes.CoworkerEscalate,
                new CoworkerEscalateRequest(message.CorrelationId, message.Kind, message.Input, message.MaxOutputTokens),
                ct).ConfigureAwait(false);
            return new CoworkerEscalateReply(result.CorrelationId, result.Text, result.Tier, result.Error);
        }
        catch (WireRequestException error)
        {
            return new CoworkerEscalateReply(message.CorrelationId, string.Empty, "cloud", error.Message);
        }
    }
}

/// <summary><see cref="IConnectivity"/> from a socket client: online while it holds an open connection and has not stopped for good.</summary>
public sealed class WireClientConnectivity(WireClient client) : IConnectivity
{
    public bool IsOnline => client.Stopped is null && client.IsConnected;
}
