using Bazaar.Contracts.Wire;

namespace Bazaar.Contracts.Coworker;

/// <summary>Request <c>coworker.escalate</c> (doc 31, Questions 7): run a local Co-Worker task on the server through the gateway. PROPOSED.</summary>
/// <param name="CorrelationId">Echoed in the result so a client never shows text for another request.</param>
/// <param name="Kind">The local task kind, such as <c>ChipSummary</c>.</param>
/// <param name="Input">The task input. Never logged.</param>
/// <param name="MaxOutputTokens">Output cap for the task.</param>
[WirePayload(WireTypes.CoworkerEscalate)]
public sealed record CoworkerEscalateRequest(string CorrelationId, string Kind, string Input, int MaxOutputTokens);

/// <summary>Result of <c>coworker.escalate</c>. A non-null <paramref name="Error"/> means no text.</summary>
/// <param name="CorrelationId">The request's id.</param>
/// <param name="Text">The server's output.</param>
/// <param name="Tier">The tier that ran it; <c>cloud</c> for a gateway call.</param>
/// <param name="Error">A message that is safe to show, or null.</param>
[WirePayload]
public sealed record CoworkerEscalateResult(string CorrelationId, string Text, string Tier, string? Error = null);
