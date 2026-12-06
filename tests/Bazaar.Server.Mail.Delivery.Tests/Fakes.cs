using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Mail.Quarantine;
using Bazaar.Server.ReaderSessions;
using PipelineSink = Bazaar.Server.Mail.Inbound.IInboundMailSink;

namespace Bazaar.Server.Mail.Delivery.Tests;

internal static class Samples
{
    public static readonly MailboxRef Box = new("bazaar.test", "ada");

    public static RawMail Raw(string text = "Subject: hi\r\n\r\nsecret body text") =>
        new("builtin", Box, Encoding.UTF8.GetBytes(text), DateTimeOffset.Parse("2026-11-30T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    public static ParsedMail Parsed(string? messageId = "<m1@example.test>", string from = "Carol <carol@sender.example>") => new(
        messageId, from, "private subject", "secret body text", null, [], false, 1, 1,
        new Dictionary<string, string> { ["Authentication-Results"] = "mx; spf=pass smtp.mailfrom=x; dkim=fail; dmarc=pass" });

    public static InboundResult Delivered(ParsedMail? parsed = null) =>
        new(InboundDisposition.Delivered, new QuarantineDecision(QuarantineAction.Deliver, []), null, parsed ?? Parsed());
}

internal sealed class FakePipeline(Func<RawMail, InboundResult> decide) : PipelineSink
{
    public int Calls { get; private set; }

    public Task<InboundResult> AcceptAsync(RawMail raw, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(decide(raw));
    }
}

internal sealed class FakeStore : IMailDeliveryStore
{
    public DeliveryMailbox? Mailbox { get; set; } = new(Guid.NewGuid(), Guid.NewGuid(), Samples.Box);

    public bool FailOnStore { get; set; }

    public List<InboundMailToStore> Stored { get; } = [];

    public Dictionary<Guid, (StoredMailState State, Guid? Gc)> States { get; } = [];

    private readonly Dictionary<string, Guid> _byKey = [];

    public Task<DeliveryMailbox?> FindMailboxAsync(MailboxRef address, CancellationToken ct) => Task.FromResult(Mailbox);

    public Task<StoredMail> StoreInboundAsync(InboundMailToStore mail, CancellationToken ct)
    {
        if (FailOnStore)
        {
            throw new InvalidOperationException("store down");
        }

        if (_byKey.TryGetValue(mail.RfcMessageId, out var existing))
        {
            return Task.FromResult(new StoredMail(existing, true));
        }

        var id = Guid.NewGuid();
        _byKey[mail.RfcMessageId] = id;
        Stored.Add(mail);
        States[id] = (mail.State, null);
        Rows[id] = mail;
        return Task.FromResult(new StoredMail(id, false));
    }

    public Task SetStateAsync(Guid messageId, StoredMailState state, Guid? gcMessageId, CancellationToken ct)
    {
        States[messageId] = (state, gcMessageId);
        return Task.CompletedTask;
    }

    /// <summary>The stored messages by id, for the held-mail methods.</summary>
    public Dictionary<Guid, InboundMailToStore> Rows { get; } = [];

    public Dictionary<Guid, int> Attempts { get; } = [];

    public Dictionary<Guid, DateTimeOffset> LastAttempt { get; } = [];

    public HashSet<Guid> Unreadable { get; } = [];

    public bool FailOnList { get; set; }

    public Task<IReadOnlyList<HeldMail>> ListHeldAsync(HeldMailQuery query, CancellationToken ct)
    {
        if (FailOnList)
        {
            throw new InvalidOperationException("store down");
        }

        var due = new List<HeldMail>();
        foreach (var (id, mail) in Rows.OrderBy(r => r.Value.ReceivedAt))
        {
            var attempts = Attempts.GetValueOrDefault(id);
            var backoff = TimeSpan.FromSeconds(Math.Min(query.BackoffBase.TotalSeconds * Math.Pow(2, Math.Max(attempts - 1, 0)), query.BackoffMax.TotalSeconds));
            if (States[id].State == StoredMailState.Held && attempts < query.MaxAttempts && mail.ReceivedAt <= query.OlderThan
                && (!LastAttempt.TryGetValue(id, out var last) || last + backoff <= query.Now))
            {
                due.Add(new HeldMail(id, Mailbox!, mail.ReceivedAt, mail.ScreenCodes, attempts));
            }
        }

        return Task.FromResult<IReadOnlyList<HeldMail>>(due.Take(query.Limit).ToList());
    }

    public Task<byte[]?> ReadRawAsync(Guid messageId, CancellationToken ct) =>
        Task.FromResult(Unreadable.Contains(messageId) || !Rows.TryGetValue(messageId, out var mail) ? null : mail.Raw.ToArray());

    public Task<int> RecordAttemptAsync(Guid messageId, DateTimeOffset at, CancellationToken ct)
    {
        if (!States.TryGetValue(messageId, out var state) || state.State != StoredMailState.Held)
        {
            return Task.FromResult(0);
        }

        LastAttempt[messageId] = at;
        return Task.FromResult(Attempts[messageId] = Attempts.GetValueOrDefault(messageId) + 1);
    }

    public Task<HeldMailStats> HeldStatsAsync(int maxAttempts, CancellationToken ct)
    {
        var held = Rows.Where(r => States[r.Key].State == StoredMailState.Held).ToList();
        return Task.FromResult(new HeldMailStats(
            held.Count, held.Count(r => Attempts.GetValueOrDefault(r.Key) >= maxAttempts), held.Count == 0 ? null : held.Min(r => r.Value.ReceivedAt)));
    }
}

internal sealed class FakeRouter(MailInboxRoute? route) : IMailInboxRouter
{
    public Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct) => Task.FromResult(route);
}

internal sealed class FakeTriage(Func<HandoverIntakeResult> result) : IMailTriage
{
    public List<(Guid Agent, Guid Message)> Calls { get; } = [];

    public Task<HandoverIntakeResult> TriageAsync(Guid agentId, Guid messageRef, ParsedMail mail, CancellationToken ct)
    {
        Calls.Add((agentId, messageRef));
        return Task.FromResult(result());
    }

    public static HandoverIntakeResult Accepted() => new HandoverIntakeResult.Stored(Guid.NewGuid(), HandoverStatus.Accepted, []);

    public static HandoverIntakeResult Quarantined() => new HandoverIntakeResult.Stored(Guid.NewGuid(), HandoverStatus.Quarantined, []);
}

internal sealed class FakePoster(bool fail = false) : IInboxMailPoster
{
    public List<InboxMailNotice> Posted { get; } = [];

    public Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct)
    {
        if (fail)
        {
            throw new InvalidOperationException("gc down");
        }

        Posted.Add(notice);
        return Task.FromResult(Guid.NewGuid());
    }
}

internal sealed class FakeLogWriter : IGcLogWriter
{
    public List<AppendRequest> Requests { get; } = [];

    public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
    }

    public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
        throw new NotSupportedException();
}

internal sealed class FakeProvisioner : IGcProvisioner
{
    public Guid? Existing { get; set; }

    public List<(Guid GcId, string Type, GcPrincipal Owner, IReadOnlyDictionary<string, string>? Metadata)> Created { get; } = [];

    public Task<bool> CreateProjectGcAsync(Guid gcId, string title, GcPrincipal owner, CancellationToken ct) => throw new NotSupportedException();

    public Task<bool> CreateAsync(Guid gcId, string typeKey, string title, GcPrincipal owner, IReadOnlyDictionary<string, string>? metadata, CancellationToken ct)
    {
        Created.Add((gcId, typeKey, owner, metadata));
        return Task.FromResult(true);
    }

    public Task<Guid?> FindAsync(string typeKey, Guid ownerId, string metadataKey, string metadataValue, CancellationToken ct) => Task.FromResult(Existing);

    public Task<bool> AddMemberAsync(Guid gcId, GcPrincipal member, CancellationToken ct) => throw new NotSupportedException();

    public Task<Guid> EnsureDmAsync(GcPrincipal first, GcPrincipal second, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeDirectory(Guid? agent) : IMailboxAgentDirectory
{
    public Task<Guid?> AgentForSoulAsync(Guid soulId, CancellationToken ct) => Task.FromResult(agent);
}

internal sealed class FakeAddresses(params string[] bazaarAddresses) : IMailboxStore
{
    private readonly HashSet<string> _known = new(bazaarAddresses, StringComparer.OrdinalIgnoreCase);

    public Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult<BuiltInMailbox?>(null);

    public Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult(_known.Contains($"{localPart}@{domain}"));
}

internal sealed class FakeGate(OutboundGateOutcome outcome) : IOutboundTierGate
{
    public Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct) => Task.FromResult(outcome);
}

internal sealed class FakeBackend(bool fail = false) : IMailBackend
{
    private int _sends;

    public int Sends => _sends;

    public Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct) => Task.FromResult<IReadOnlyList<RawMail>>([]);

    public Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct)
    {
        Interlocked.Increment(ref _sends);
        return fail
            ? Task.FromException<SendReceipt>(new InvalidOperationException("smtp down"))
            : Task.FromResult(new SendReceipt(mail.Key, "backend-id", false));
    }

    public Task<BackendHealth> ProbeAsync(CancellationToken ct) => Task.FromResult(new BackendHealth(true, null));
}

internal sealed class FixedResolver(IMailBackend? backend) : IOutboundBackendResolver
{
    public IMailBackend? Resolve(MailboxRef from) => backend;
}
