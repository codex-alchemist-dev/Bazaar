using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Tests.Support;

/// <summary>A mailbox store held in memory. Domains carry a back end kind and a state, like <c>mail_domain</c>.</summary>
internal sealed class InMemoryMailboxStore : IMailboxStore
{
    private readonly ConcurrentDictionary<(string Domain, string Local), (Guid Id, bool DeliverableDomain, bool ActiveMailbox)> _boxes = new();

    public bool Throws { get; set; }

    public void Add(string domain, string local, bool builtInDomain = true, bool activeDomain = true, bool activeMailbox = true) =>
        _boxes[(domain, local)] = (Guid.NewGuid(), builtInDomain && activeDomain, activeMailbox);

    public Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct)
    {
        if (Throws)
        {
            throw new InvalidOperationException("store down");
        }

        return Task.FromResult(_boxes.TryGetValue((domain, localPart), out var box) && box.DeliverableDomain && box.ActiveMailbox
            ? new BuiltInMailbox(box.Id, new MailboxRef(domain, localPart))
            : null);
    }

    public Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct)
    {
        if (Throws)
        {
            throw new InvalidOperationException("store down");
        }

        return Task.FromResult(_boxes.ContainsKey((domain, localPart)));
    }
}

/// <summary>An in-memory <see cref="IMailboxAuthenticator"/>: credentials are hashed, revocable, and verify never says why it denied.</summary>
internal sealed class InMemoryMailboxAuthenticator : IMailboxAuthenticator
{
    private readonly ConcurrentDictionary<Guid, (MailboxRef Mailbox, byte[] Hash, bool Revoked)> _credentials = new();

    /// <summary>Every attempt seen, to check the remote address reaches the authenticator.</summary>
    public ConcurrentQueue<IPAddress?> Remotes { get; } = new();

    public Task<MailboxCredentialIssue> IssueAsync(MailboxRef mailbox, string label, CancellationToken ct)
    {
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var id = Guid.NewGuid();
        _credentials[id] = (mailbox, SHA256.HashData(Encoding.UTF8.GetBytes(secret)), false);
        return Task.FromResult(new MailboxCredentialIssue(id, secret));
    }

    public Task<bool> RevokeAsync(Guid credentialId, CancellationToken ct)
    {
        if (!_credentials.TryGetValue(credentialId, out var credential) || credential.Revoked)
        {
            return Task.FromResult(false);
        }

        _credentials[credentialId] = credential with { Revoked = true };
        return Task.FromResult(true);
    }

    public Task<MailboxAuthResult> VerifyAsync(MailboxAuthAttempt attempt, CancellationToken ct)
    {
        Remotes.Enqueue(attempt.Remote);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(attempt.Secret));
        foreach (var credential in _credentials.Values)
        {
            if (!credential.Revoked
                && string.Equals(credential.Mailbox.Address, attempt.UserName, StringComparison.OrdinalIgnoreCase)
                && CryptographicOperations.FixedTimeEquals(credential.Hash, hash))
            {
                return Task.FromResult(MailboxAuthResult.Granted(credential.Mailbox));
            }
        }

        return Task.FromResult(MailboxAuthResult.Denied);
    }
}

/// <summary>Records every hand-over and answers with a fixed outcome.</summary>
internal sealed class RecordingSink : IInboundMailSink, IMailSubmissionSink
{
    public ConcurrentQueue<RawMail> Inbound { get; } = new();

    public ConcurrentQueue<OutboundMail> Outbound { get; } = new();

    public MailHandOverResult Answer { get; set; } = MailHandOverResult.Accepted;

    public Task<MailHandOverResult> DeliverAsync(RawMail mail, CancellationToken ct)
    {
        Inbound.Enqueue(mail);
        return Task.FromResult(Answer);
    }

    public Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct)
    {
        Outbound.Enqueue(mail);
        return Task.FromResult(Answer);
    }
}

/// <summary>A throwaway self-signed certificate for the loopback tests.</summary>
internal static class TestCertificate
{
    public static X509Certificate2 Create()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }
}
