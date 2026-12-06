using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.ReaderSessions;

namespace Bazaar.Server.Mail;

/// <summary>
/// The mail route into a reader session (doc 22 inbound flow step 5, doc 15 "Reader and actor sessions (v1)"). Inbound mail text is
/// untrusted: it goes to a tool-less, hard-tainted reader that returns a <c>mail_triage</c> hand-over, and only the validated fields
/// reach the agent's actor sessions. Nothing here reads a mail body into an actor context.
/// </summary>
public interface IMailTriage
{
    /// <summary>
    /// Runs the reader over one screened (non-quarantined) message addressed to <paramref name="agentId"/>. <paramref name="messageRef"/>
    /// is the stored <c>mail_message</c> id, which becomes the hand-over's lineage. A failed or refused session stores nothing.
    /// </summary>
    Task<HandoverIntakeResult> TriageAsync(Guid agentId, Guid messageRef, ParsedMail mail, CancellationToken ct);
}
