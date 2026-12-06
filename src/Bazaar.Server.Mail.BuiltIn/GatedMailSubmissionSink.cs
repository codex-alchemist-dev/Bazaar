namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Puts the send gates (<see cref="IMailSendGate"/>) in front of the submission sink, so the built-in server's own submissions are held
/// the same way as every other outbound message (for example while an incident freezes risky changes). A held submission is answered as a
/// temporary failure (SMTP 451), so the client keeps the message and retries; nothing reaches the inner sink. With no gate registered it
/// passes straight through. A gate that throws holds the submission the same way (fail closed) instead of letting it through.
/// </summary>
internal sealed class GatedMailSubmissionSink(IMailSubmissionSink inner, IEnumerable<IMailSendGate> gates) : IMailSubmissionSink
{
    private readonly IMailSendGate[] _gates = [.. gates];

    public async Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct)
    {
        foreach (var gate in _gates)
        {
            bool allowed;
            try
            {
                allowed = await gate.MaySendAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return MailHandOverResult.Temporary;
            }

            if (!allowed)
            {
                return MailHandOverResult.Temporary;
            }
        }

        try
        {
            return await inner.SubmitAsync(mail, ct).ConfigureAwait(false);
        }
        catch (MailSendHeldException)
        {
            return MailHandOverResult.Temporary;
        }
    }
}
