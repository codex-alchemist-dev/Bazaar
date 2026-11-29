namespace Bazaar.Server.Mail;

/// <summary>A login for one provider account. Resolved at call time from the server's secret store; never cached in options.</summary>
public sealed record MailCredential(string UserName, string Password);

/// <summary>Resolves the login for a mailbox. Implemented over the Identity Service's ISecretStore (doc 14).</summary>
public interface IMailCredentialSource
{
    Task<MailCredential> GetAsync(MailboxRef box, CancellationToken ct);
}
