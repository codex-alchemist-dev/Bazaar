using System.Collections.Concurrent;
using Bazaar.Server.Kodo.Incidents;

namespace Bazaar.Server.Mail.IncidentFreeze;

/// <summary>
/// The outbound mail path's part of the Kodo incident freeze (doc 46 section 16.3 item 2). While an incident is open the send path holds new messages, so no
/// new message is sent; a held message records nothing and is sent when its caller retries with the same key after the last incident exits. It is both the <see cref="IKodoFreezeListener"/>
/// the incident module calls and the <see cref="IMailSendGate"/> the mail send ledger asks, over one in-memory set of open incident ids. Applying and
/// releasing are idempotent. A message already being sent is not interrupted. The set is rebuilt after a restart by the incident module's recovery pass.
/// </summary>
public sealed class MailIncidentFreeze : IKodoFreezeListener, IMailSendGate
{
    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "mail.send";

    /// <summary>True while at least one incident holds the freeze.</summary>
    public bool IsFrozen => !_open.IsEmpty;

    /// <inheritdoc />
    public ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open[incidentId] = 0;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open.TryRemove(incidentId, out _);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> MaySendAsync(CancellationToken ct) => ValueTask.FromResult(!IsFrozen);
}
