using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

/// <summary>Answers every request with one canned <c>gc.list</c> reply, and remembers the last request type and payload.</summary>
internal sealed class FakeGcListRequester(GcListReply reply) : IWireRequester
{
    public string? Type { get; private set; }

    public GcListRequest? Sent { get; private set; }

    public Task<TResponse> RequestAsync<TRequest, TResponse>(string type, TRequest payload, CancellationToken cancellationToken = default)
    {
        Type = type;
        Sent = payload as GcListRequest;
        return Task.FromResult((TResponse)(object)reply);
    }
}
