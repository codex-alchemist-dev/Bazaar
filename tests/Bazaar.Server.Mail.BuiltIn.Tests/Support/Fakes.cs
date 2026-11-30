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

    /// <summary>The mailbox id of a configured address.</summary>
    public Guid IdOf(string domain, string local) => _boxes[(domain, local)].Id;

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

/// <summary>
/// A read store held in memory that follows the <see cref="IMailboxReadStore"/> contract: only accepted states are visible
/// (inbound received, delivered, released; outbound sent), expunged messages are gone, and every call is keyed by the mailbox.
/// </summary>
internal sealed class InMemoryReadStore : IMailboxReadStore
{
    private static readonly HashSet<string> _visibleStates = ["received", "delivered", "released", "sent"];

    private readonly Lock _gate = new();
    private readonly List<Stored> _messages = [];
    private readonly Dictionary<Guid, long> _next = [];

    public long UidValidity { get; set; } = 4242;

    public bool Throws { get; set; }

    /// <summary>Every call made, as <c>method:mailbox</c>, so a test can see which mailbox ids were asked for.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Adds a message to a mailbox and returns its UID. UIDs rise per mailbox and are never reused.</summary>
    public long Add(
        Guid mailbox,
        string raw,
        MailFolder folder = MailFolder.Inbox,
        string state = "received",
        string? from = "sender@example.test",
        DateTimeOffset? date = null)
    {
        lock (_gate)
        {
            _next.TryGetValue(mailbox, out var uid);
            uid++;
            _next[mailbox] = uid;
            _messages.Add(new Stored(mailbox, folder, uid, MailMarks.None, Encoding.UTF8.GetBytes(raw), date ?? new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), from, state, false));
            return uid;
        }
    }

    public MailMarks FlagsOf(Guid mailbox, long uid)
    {
        lock (_gate)
        {
            return _messages.Single(m => m.Mailbox == mailbox && m.Uid == uid).Flags;
        }
    }

    public bool IsExpunged(Guid mailbox, long uid)
    {
        lock (_gate)
        {
            return _messages.Single(m => m.Mailbox == mailbox && m.Uid == uid).Expunged;
        }
    }

    public Task<MailFolderStatus> GetStatusAsync(Guid mailboxId, MailFolder folder, CancellationToken ct)
    {
        Enter(nameof(GetStatusAsync), mailboxId);
        lock (_gate)
        {
            var visible = Visible(mailboxId, folder).ToList();
            _next.TryGetValue(mailboxId, out var last);
            return Task.FromResult(new MailFolderStatus(UidValidity, last + 1, visible.Count, visible.Count(m => (m.Flags & MailMarks.Seen) == 0)));
        }
    }

    public Task<IReadOnlyList<MailMessageSummary>> ListAsync(Guid mailboxId, MailFolder folder, int max, CancellationToken ct)
    {
        Enter(nameof(ListAsync), mailboxId);
        lock (_gate)
        {
            IReadOnlyList<MailMessageSummary> list = Visible(mailboxId, folder)
                .OrderByDescending(m => m.Uid).Take(max).OrderBy(m => m.Uid)
                .Select(m => new MailMessageSummary(m.Uid, m.Flags, m.Raw.Length, m.Date, m.From)).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<byte[]?> ReadAsync(Guid mailboxId, MailFolder folder, long uid, CancellationToken ct)
    {
        Enter(nameof(ReadAsync), mailboxId);
        lock (_gate)
        {
            return Task.FromResult(Visible(mailboxId, folder).FirstOrDefault(m => m.Uid == uid)?.Raw.ToArray());
        }
    }

    public Task<MailMarks?> UpdateFlagsAsync(Guid mailboxId, MailFolder folder, long uid, MailMarks add, MailMarks remove, CancellationToken ct)
    {
        Enter(nameof(UpdateFlagsAsync), mailboxId);
        lock (_gate)
        {
            var index = _messages.FindIndex(m => m.Mailbox == mailboxId && m.Folder == folder && m.Uid == uid && IsVisible(m));
            if (index < 0)
            {
                return Task.FromResult<MailMarks?>(null);
            }

            var flags = (_messages[index].Flags | add) & ~remove;
            _messages[index] = _messages[index] with { Flags = flags };
            return Task.FromResult<MailMarks?>(flags);
        }
    }

    public Task<IReadOnlyList<long>> ExpungeAsync(Guid mailboxId, MailFolder folder, CancellationToken ct)
    {
        Enter(nameof(ExpungeAsync), mailboxId);
        lock (_gate)
        {
            var uids = new List<long>();
            for (var i = 0; i < _messages.Count; i++)
            {
                var m = _messages[i];
                if (m.Mailbox == mailboxId && m.Folder == folder && IsVisible(m) && (m.Flags & MailMarks.Deleted) != 0)
                {
                    _messages[i] = m with { Expunged = true };
                    uids.Add(m.Uid);
                }
            }

            uids.Sort();
            return Task.FromResult<IReadOnlyList<long>>(uids);
        }
    }

    private void Enter(string method, Guid mailbox)
    {
        lock (_gate)
        {
            Calls.Add(method + ":" + mailbox);
        }

        if (Throws)
        {
            throw new InvalidOperationException("store down");
        }
    }

    private static bool IsVisible(Stored m) => !m.Expunged && _visibleStates.Contains(m.State);

    private IEnumerable<Stored> Visible(Guid mailbox, MailFolder folder) =>
        _messages.Where(m => m.Mailbox == mailbox && m.Folder == folder && IsVisible(m));

    private sealed record Stored(Guid Mailbox, MailFolder Folder, long Uid, MailMarks Flags, byte[] Raw, DateTimeOffset Date, string? From, string State, bool Expunged);
}
