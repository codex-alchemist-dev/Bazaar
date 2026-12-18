namespace Bazaar.Server.VmTransport;

/// <summary>The host's answer to one guest tool call (doc 17 "In-VM bazaar command"; PROPOSED).</summary>
/// <param name="Status"><c>ran</c>, <c>refused</c> or <c>fault</c> (the guest wire's <c>ToolCallStatus</c> values).</param>
/// <param name="ResultJson">The tool's JSON result when it ran, else a JSON object with the reason.</param>
public sealed record GuestToolCallReply(string Status, string ResultJson);

/// <summary>
/// Runs a tool call a guest sent on its channel (the in-VM <c>bazaar</c> command). The frame carries no identity: the handler must take the
/// caller from <paramref name="channel"/>, which is the channel the frame arrived on, and refuse when that channel is not the open, served
/// channel of <paramref name="vmId"/>. Implemented by <c>Bazaar.Server.Coding.GuestTools</c>; with none registered every call is refused.
/// </summary>
public interface IGuestToolCallHandler
{
    /// <summary>Handles one call. Never throws for a refusal: it answers <c>refused</c>.</summary>
    /// <param name="vmId">The VM the channel was opened for (its Hello matched it).</param>
    /// <param name="channel">The channel the frame arrived on.</param>
    /// <param name="tool">The tool name; empty asks for the list of tools the caller may use.</param>
    /// <param name="argumentsJson">The arguments as JSON text.</param>
    /// <param name="ct">Cancelled when the channel ends.</param>
    Task<GuestToolCallReply> HandleAsync(Guid vmId, IGuestChannel channel, string tool, string argumentsJson, CancellationToken ct);
}
