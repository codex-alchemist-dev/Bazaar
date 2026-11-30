using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Mail.Quarantine;

namespace Bazaar.Server.Mail.Inbound;

/// <summary>What the inbound pipeline did with one message.</summary>
public enum InboundDisposition
{
    /// <summary>Every screen passed. The message may go on to the reader session and the agent's inbox GC (doc 22 steps 5 and 6).</summary>
    Delivered,

    /// <summary>The message is held outside all agent context.</summary>
    Quarantined,

    /// <summary>Auto-submitted mail, dropped to prevent loops (doc 22 inbound step 2).</summary>
    Dropped,
}

/// <summary>The pipeline's result for one message.</summary>
/// <param name="Disposition">What happened.</param>
/// <param name="Decision">The screening decision with every reason. Empty reasons for Delivered and Dropped.</param>
/// <param name="QuarantineId">The quarantine entry id when the message was newly held.</param>
/// <param name="Parsed">The parsed message when it parsed and was delivered, else null. It carries content: callers must not log or store it.</param>
public sealed record InboundResult(InboundDisposition Disposition, QuarantineDecision Decision, Guid? QuarantineId, ParsedMail? Parsed);

/// <summary>
/// The entry point that mail back ends call with a raw message (doc 22 inbound flow, steps 2 to 4 and 7). It parses within the
/// limits, drops auto-submitted mail, and runs the always-on quarantine. Delivering clean mail to a reader session and the
/// inbox GC is a later step and is not done here.
/// </summary>
public interface IInboundMailSink
{
    /// <summary>Accepts one raw message. A message that breaks a hard parse limit is held, never partly processed.</summary>
    Task<InboundResult> AcceptAsync(RawMail raw, CancellationToken ct);
}
