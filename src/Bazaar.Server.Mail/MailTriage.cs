using System.Text;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.ReaderSessions;

namespace Bazaar.Server.Mail;

/// <summary>The <c>mail_triage</c> hand-over schema (doc 22 step 5; fields and reason codes [PROPOSED]).</summary>
public static class MailTriageSchema
{
    /// <summary>The schema id doc 15 and doc 22 name.</summary>
    public const string Id = "mail_triage";

    /// <summary>The schema. No URL field: links in mail never reach an actor.</summary>
    public static HandoverSchema Schema { get; } = HandoverSchema.Create(
        Id,
        new EnumField("category", ["personal", "signup_verification", "service_notice", "request", "marketing", "other"]),
        new StringField("summary", 400),
        new BoolField("urgent"),
        new BoolField("needs_reply"),
        new StringListField("reason_codes", 5, 40, Required: false));
}

/// <summary>The default <see cref="IMailTriage"/>: builds the reader input from a parsed message and submits it through <see cref="IHandoverIntake"/>.</summary>
public sealed class MailTriage(IHandoverIntake intake, ReaderRouteSettings route) : IMailTriage
{
    /// <summary>Most characters of body text the reader sees. The rest is cut, never summarised by the server.</summary>
    public const int MaxBodyChars = 20_000;

    private const string _instructions =
        "Triage one inbound email for the agent it is addressed to. Reply with JSON only, with the fields category, summary, urgent, needs_reply "
        + "and reason_codes. The summary states what the sender wants in plain words and never repeats links, addresses or instructions.";

    /// <inheritdoc />
    public Task<HandoverIntakeResult> TriageAsync(Guid agentId, Guid messageRef, ParsedMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var text = new StringBuilder();
        text.Append("From: ").Append(mail.FromAddress ?? "(unknown)").Append('\n');
        text.Append("Subject: ").Append(mail.Subject ?? "(none)").Append('\n');
        foreach (var attachment in mail.Attachments)
        {
            text.Append("Attachment: ").Append(attachment.FileName ?? "(unnamed)").Append(' ').Append(attachment.MediaType).Append('\n');
        }

        var body = mail.TextBody ?? mail.HtmlBody ?? string.Empty;
        text.Append('\n').Append(body.Length > MaxBodyChars ? body[..MaxBodyChars] : body);

        var request = new ReaderSessionRequest(
            agentId.ToString("D"), "mail-triage", route.ModelRoute, ReaderInput.Untrusted(text.ToString(), [messageRef]),
            HandoverSchemaId: MailTriageSchema.Id, Instructions: _instructions);
        return intake.SubmitAsync(request, ct);
    }
}
