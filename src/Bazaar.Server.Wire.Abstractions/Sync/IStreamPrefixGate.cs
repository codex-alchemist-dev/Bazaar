using Bazaar.Contracts.Gc;

namespace Bazaar.Server.Wire.Sync;

/// <summary>
/// Decides who may subscribe to a family of named, non-GC streams that share a prefix, such as <c>pane:&lt;terminalId&gt;</c> (doc 55,
/// section 6.1). It is <see cref="IStreamGate"/> for streams whose name carries an id. Exactly one gate may own a prefix, and the
/// engine refuses to start with two; a stream no gate owns is answered <c>denied</c>, like any unknown stream. An exact-name
/// <see cref="IStreamGate"/> wins over a prefix gate. There is no replay: the opening event, if any, is sent once after the response.
/// </summary>
public interface IStreamPrefixGate
{
    /// <summary>The prefix this gate owns, including its separator, for example <c>pane:</c>. Never empty.</summary>
    string Prefix { get; }

    /// <summary>True when the principal may subscribe to <paramref name="stream"/>, a name that starts with <see cref="Prefix"/>.</summary>
    ValueTask<bool> CanSubscribeAsync(Guid principalId, PrincipalKind principalKind, string stream, CancellationToken ct);

    /// <summary>The event to send once the subscribe response is queued, or null for none. The default sends nothing.</summary>
    ValueTask<StreamOpening?> OpenAsync(Guid principalId, PrincipalKind principalKind, string stream, CancellationToken ct) =>
        ValueTask.FromResult<StreamOpening?>(null);
}
