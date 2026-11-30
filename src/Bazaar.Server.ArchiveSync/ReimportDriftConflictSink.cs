using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Reimport;

namespace Bazaar.Server.ArchiveSync;

/// <summary>
/// Hands drift to the Reimport decision store (doc 76 section 9.3 item 4): one <c>reimport_conflict</c> row per drifted object with
/// target kind <c>archive_object</c>, so the review pane lists them beside the others. Base, ours and theirs are the three content hashes.
/// It only records. No decision on an <c>archive_object</c> conflict has a write behind it yet (see the module's open questions).
/// </summary>
public sealed class ReimportDriftConflictSink(IReimportSessionStore sessions, TimeProvider? time = null, int sessionTtlDays = 30) : IArchiveConflictSink
{
    /// <summary>The target kind of the stored conflicts.</summary>
    public const string TargetKind = "archive_object";

    /// <summary>The conflict field: the object's content hash.</summary>
    public const string Field = "sha256";

    /// <inheritdoc />
    public async ValueTask RecordDriftAsync(IReadOnlyList<ArchiveDrift> drifts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(drifts);
        if (drifts.Count == 0)
        {
            return;
        }

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var sessionId = Guid.NewGuid();
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', drifts.Select(d => d.TargetId + "/" + d.ObjectKey)))));
        var session = new ReimportSession(
            sessionId, null, ArchiveAudit.Service, ReimportSessionState.AwaitingReview, 0, drifts.Count, drifts.Count, digest, now, now.AddDays(Math.Max(1, sessionTtlDays)));
        await sessions.SaveSessionAsync(session, ct);
        await sessions.SaveConflictsAsync(
            [.. drifts.Select(d => new ReimportConflict(
                Guid.NewGuid(), sessionId, TargetKind, d.TargetId + "/" + d.ObjectKey, Field, d.Base, d.Local, d.Remote, d.TargetId))],
            ct);
    }
}
