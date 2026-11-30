using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>
/// The re-import service flow (doc 76 section 6.7): submit, verify token, scan, project, load the snapshot base, read ours, resolve with
/// the pure resolver, persist the session, commit clean fields, human review, commit. Rules it keeps: a missing, expired or unverifiable
/// token or snapshot rejects the submission with no write; a conflict is never resolved without a decision record; a decision is never
/// applied against an ours the human did not see; every write goes through an <see cref="IReimportTarget"/> and is attributed.
/// Mutations are serialised by one gate, which is correct for one host. A multi-host deployment needs row locks in the Postgres store.
/// </summary>
public sealed class ReimportService : IReimportService, IDisposable
{
    private readonly Dictionary<string, IReimportTarget> _targets;
    private readonly ISnapshotStore _snapshots;
    private readonly IReimportSessionStore _sessions;
    private readonly ISnapshotTokenVerifier _verifier;
    private readonly IReimportContentScanner _scanner;
    private readonly IOnBehalfOfAuthorizer _onBehalf;
    private readonly IReimportSettings _settings;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the service over its ports.</summary>
    public ReimportService(
        IEnumerable<IReimportTarget> targets, ISnapshotStore snapshots, IReimportSessionStore sessions,
        ISnapshotTokenVerifier verifier, IReimportContentScanner scanner, IOnBehalfOfAuthorizer onBehalf,
        IReimportSettings settings, IAuditLog audit, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _targets = targets.ToDictionary(t => t.Kind, StringComparer.Ordinal);
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _onBehalf = onBehalf ?? throw new ArgumentNullException(nameof(onBehalf));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Releases the mutation gate.</summary>
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async ValueTask<ReimportSession> SubmitAsync(ReimportSubmission submission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submission);
        await _gate.WaitAsync(ct);
        try
        {
            return await SubmitCoreAsync(submission, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<ReimportSession> SubmitCoreAsync(ReimportSubmission submission, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var sessionId = Guid.NewGuid();
        var expires = now.AddDays(Math.Max(1, _settings.SessionTtlDays));
        var actor = submission.SubmittedBy;

        ReimportSession Failed(string error, Guid? snapshotId = null, IReadOnlyList<RejectedField>? rejected = null) =>
            new(sessionId, snapshotId, actor, ReimportSessionState.Failed, 0, 0, 0, submission.SourceSha256 ?? string.Empty, now, expires)
            {
                Error = error,
                Rejected = rejected ?? [],
            };

        async ValueTask<ReimportSession> Reject(string error, string reason, Guid? snapshotId = null)
        {
            var failed = Failed(error, snapshotId);
            await _sessions.SaveSessionAsync(failed, ct);
            await AppendAsync(actor, null, ReimportAuditKinds.TokenRejected, now, ct,
                ("session", sessionId.ToString("D")), ("error", error), ("reason", reason));
            return failed;
        }

        if (string.IsNullOrWhiteSpace(submission.RoundTripToken))
        {
            return await Reject(ReimportErrors.MissingToken, "The source carries no round-trip token. Ask for a fresh export.");
        }

        var verification = await _verifier.VerifyAsync(submission.RoundTripToken, now, ct);
        if (!verification.Valid || verification.TokenId is not { } tokenId)
        {
            return await Reject(ReimportErrors.TokenRejected, verification.Reason ?? "The round-trip token could not be verified.");
        }

        var snapshot = await _snapshots.GetByTokenAsync(tokenId, ct);
        if (snapshot is null)
        {
            return await Reject(ReimportErrors.MissingSnapshot, "The snapshot base for this token is gone. Ask for a fresh export; nothing was changed.");
        }

        if (snapshot.ExpiresAt is { } snapshotExpiry && snapshotExpiry <= now)
        {
            return await Reject(ReimportErrors.SnapshotExpired, "The snapshot base has expired. Ask for a fresh export.", snapshot.SnapshotId);
        }

        if (submission.Records is null || submission.Records.Count == 0 || string.IsNullOrWhiteSpace(submission.SourceSha256))
        {
            var invalid = Failed(ReimportErrors.InvalidSubmission, snapshot.SnapshotId);
            await _sessions.SaveSessionAsync(invalid, ct);
            return invalid;
        }

        var verdict = await _scanner.ScanAsync(submission, ct);
        if (!verdict.Clean)
        {
            var refused = Failed(ReimportErrors.ScanRefused, snapshot.SnapshotId);
            await _sessions.SaveSessionAsync(refused, ct);
            await AppendAsync(actor, null, ReimportAuditKinds.TokenRejected, now, ct,
                ("session", sessionId.ToString("D")), ("error", ReimportErrors.ScanRefused), ("reason", verdict.Reason ?? "scan refused"));
            return refused;
        }

        var items = snapshot.Items.ToDictionary(i => (i.TargetKind, i.TargetId));
        var conflicts = new List<ReimportConflict>();
        var pending = new List<PendingWrite>();
        var rejectedAll = new List<RejectedField>();

        foreach (var record in submission.Records)
        {
            if (!_targets.TryGetValue(record.TargetKind, out var target))
            {
                rejectedAll.Add(new RejectedField(record.TargetKind, record.TargetId, "*", null, "No re-import target is installed for this kind."));
                continue;
            }

            if (!items.TryGetValue((record.TargetKind, record.TargetId), out var item))
            {
                rejectedAll.Add(new RejectedField(record.TargetKind, record.TargetId, "*", null, "The object is not in the snapshot base."));
                continue;
            }

            if (!await target.IsWritableAsync(record.TargetId, ct))
            {
                rejectedAll.Add(new RejectedField(record.TargetKind, record.TargetId, "*", null, "The object is read-only (erased, or not re-importable)."));
                continue;
            }

            var theirs = FieldProjector.Project(target.Projection, record.TargetKind, record.TargetId, record.Fields);
            var baseline = FieldProjector.Project(target.Projection, record.TargetKind, record.TargetId, item.Fields);
            var ours = FieldProjector.Project(target.Projection, record.TargetKind, record.TargetId,
                await target.ReadOursAsync(record.TargetId, ct));
            rejectedAll.AddRange(theirs.Rejected);

            var outcome = ThreeWayResolver.ResolveFor(record.TargetKind, record.TargetId, baseline.Fields, ours.Fields, theirs.Fields);
            foreach (var c in outcome.Conflicts)
            {
                conflicts.Add(new ReimportConflict(
                    Guid.NewGuid(), sessionId, c.TargetKind, c.TargetId, c.Field, c.Base, c.Ours, c.Theirs, record.GroupKey));
            }

            if (outcome.AppliedFields.Count > 0)
            {
                pending.Add(new PendingWrite(
                    record.TargetKind, record.TargetId,
                    outcome.AppliedFields.ToDictionary(f => f, f => outcome.Resolved[f], StringComparer.Ordinal)));
            }
        }

        if (conflicts.Count > Math.Max(100, _settings.MaxConflictsPerSession))
        {
            var tooMany = Failed(ReimportErrors.TooManyConflicts, snapshot.SnapshotId, rejectedAll);
            await _sessions.SaveSessionAsync(tooMany, ct);
            return tooMany;
        }

        var appliedCount = pending.Sum(p => p.Fields.Count);
        var session = new ReimportSession(
            sessionId, snapshot.SnapshotId, actor, ReimportSessionState.Diffed, 0, conflicts.Count, conflicts.Count,
            submission.SourceSha256, now, expires)
        {
            Rejected = rejectedAll,
        };
        await _sessions.SaveSessionAsync(session, ct);
        await _sessions.SaveConflictsAsync(conflicts, ct);
        await _sessions.SavePendingAsync(sessionId, pending, ct);
        await AppendAsync(actor, null, ReimportAuditKinds.Submitted, now, ct,
            ("session", sessionId.ToString("D")), ("snapshot", snapshot.SnapshotId.ToString("D")),
            ("source_sha256", submission.SourceSha256), ("records", submission.Records.Count), ("trust", "external"));
        await AppendAsync(actor, null, ReimportAuditKinds.Diffed, now, ct,
            ("session", sessionId.ToString("D")), ("fields_applied", appliedCount), ("conflicts", conflicts.Count), ("rejected", rejectedAll.Count));

        if (conflicts.Count == 0 || _settings.CommitCleanFirst)
        {
            session = await CommitPendingAsync(session, actor, ct);
        }
        else
        {
            session = session with { State = ReimportSessionState.AwaitingReview };
            await _sessions.SaveSessionAsync(session, ct);
        }

        return session with { Conflicts = conflicts };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Principal submittedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submittedBy);
        await _gate.WaitAsync(ct);
        try
        {
            var open = new List<ReimportSession>();
            foreach (var session in await _sessions.ListOpenAsync(submittedBy, ct))
            {
                var current = await ExpireIfDueAsync(session, ct);
                if (current.State is ReimportSessionState.Diffed or ReimportSessionState.AwaitingReview)
                {
                    open.Add(current);
                }
            }

            return open;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<ReimportSession?> GetAsync(Guid sessionId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var session = await _sessions.GetSessionAsync(sessionId, ct);
            if (session is null)
            {
                return null;
            }

            session = await ExpireIfDueAsync(session, ct);
            return session with { Conflicts = await _sessions.ListConflictsAsync(sessionId, ct) };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<ConflictDecisionResult> DecideAsync(
        Guid conflictId, ConflictDecision decision, Principal decidedBy, Principal? onBehalfOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(decidedBy);
        await _gate.WaitAsync(ct);
        try
        {
            return await DecideCoreAsync(conflictId, decision, decidedBy, onBehalfOf, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ConflictDecisionResult>> DecideGroupAsync(
        Guid sessionId, string groupKey, ConflictChoice choice, string confirmedGroupKey,
        Principal decidedBy, Principal? onBehalfOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decidedBy);
        if (string.IsNullOrEmpty(groupKey) || !string.Equals(groupKey, confirmedGroupKey, StringComparison.Ordinal))
        {
            return [new ConflictDecisionResult(ConflictDecisionOutcome.GroupNotConfirmed, null, "A grouped decision needs the explicit confirmation of exactly that group.")];
        }

        if (choice == ConflictChoice.ManualValue)
        {
            return [new ConflictDecisionResult(ConflictDecisionOutcome.InvalidDecision, null, "A manual value is decided per field, never for a group.")];
        }

        await _gate.WaitAsync(ct);
        try
        {
            var open = (await _sessions.ListConflictsAsync(sessionId, ct))
                .Where(c => c.State != ConflictState.Resolved && string.Equals(c.GroupKey, groupKey, StringComparison.Ordinal))
                .ToList();
            var results = new List<ConflictDecisionResult>(open.Count);
            foreach (var conflict in open)
            {
                results.Add(await DecideCoreAsync(conflict.ConflictId, new ConflictDecision(choice), decidedBy, onBehalfOf, ct));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<ReimportSession> CommitAsync(Guid sessionId, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        await _gate.WaitAsync(ct);
        try
        {
            var session = await _sessions.GetSessionAsync(sessionId, ct)
                ?? throw new ArgumentException("No such re-import session.", nameof(sessionId));
            session = await ExpireIfDueAsync(session, ct);
            if (session.State is ReimportSessionState.Abandoned or ReimportSessionState.Failed or ReimportSessionState.Complete)
            {
                return session with { Conflicts = await _sessions.ListConflictsAsync(sessionId, ct) };
            }

            session = await CommitPendingAsync(session, by, ct);
            return session with { Conflicts = await _sessions.ListConflictsAsync(sessionId, ct) };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<ConflictDecisionResult> DecideCoreAsync(
        Guid conflictId, ConflictDecision decision, Principal decidedBy, Principal? onBehalfOf, CancellationToken ct)
    {
        var conflict = await _sessions.GetConflictAsync(conflictId, ct);
        if (conflict is null)
        {
            return new ConflictDecisionResult(ConflictDecisionOutcome.NotFound, null);
        }

        var session = await _sessions.GetSessionAsync(conflict.SessionId, ct);
        if (session is not null)
        {
            session = await ExpireIfDueAsync(session, ct);
        }

        if (session is null || session.State != ReimportSessionState.AwaitingReview)
        {
            return new ConflictDecisionResult(ConflictDecisionOutcome.SessionNotOpen, conflict);
        }

        if (conflict.State == ConflictState.Resolved)
        {
            return new ConflictDecisionResult(ConflictDecisionOutcome.AlreadyDecided, conflict);
        }

        if (onBehalfOf is not null
            && (!_settings.AllowOnBehalfOf || !await _onBehalf.MayActForAsync(decidedBy, onBehalfOf, ct)))
        {
            return new ConflictDecisionResult(ConflictDecisionOutcome.OnBehalfOfRefused, conflict);
        }

        if (!_targets.TryGetValue(conflict.TargetKind, out var target) || !target.ConflictChoices.Contains(decision.Choice))
        {
            return new ConflictDecisionResult(ConflictDecisionOutcome.ChoiceNotOffered, conflict);
        }

        string? value = null;
        if (decision.Choice == ConflictChoice.ManualValue)
        {
            if (decision.ManualValue is null
                || !target.Projection.TryProject(conflict.Field, decision.ManualValue, out value, out _))
            {
                return new ConflictDecisionResult(ConflictDecisionOutcome.InvalidDecision, conflict, "The manual value is missing or cannot be read as this field's type.");
            }
        }
        else if (decision.Choice == ConflictChoice.TakeTheirs)
        {
            value = conflict.Theirs;
        }

        // Stale check: never decide against an ours the human did not see (doc 76 section 6.3).
        var currentOurs = FieldProjector.Project(target.Projection, conflict.TargetKind, conflict.TargetId,
            await target.ReadOursAsync(conflict.TargetId, ct));
        currentOurs.Fields.TryGetValue(conflict.Field, out var oursNow);
        if (!string.Equals(oursNow, conflict.Ours, StringComparison.Ordinal))
        {
            var stale = conflict with { State = ConflictState.Stale, Ours = oursNow };
            await _sessions.SaveConflictsAsync([stale], ct);
            return new ConflictDecisionResult(ConflictDecisionOutcome.Stale, stale, "Ours changed after the diff. Review the new value and decide again.");
        }

        var wrote = false;
        if (decision.Choice != ConflictChoice.KeepOurs)
        {
            var result = await target.ApplyAsync(
                conflict.TargetId, new Dictionary<string, string?>(StringComparer.Ordinal) { [conflict.Field] = value },
                decidedBy, new ReimportAttribution(conflict.SessionId), ct);
            if (!result.Ok)
            {
                return new ConflictDecisionResult(ConflictDecisionOutcome.TargetRefused, conflict, result.ErrorCode);
            }

            wrote = true;
        }

        var now = _time.GetUtcNow();
        var decided = conflict with
        {
            State = ConflictState.Resolved,
            Choice = decision.Choice,
            ManualValue = decision.Choice == ConflictChoice.ManualValue ? value : null,
            DecidedBy = decidedBy,
            OnBehalfOf = onBehalfOf,
            DecidedAt = now,
        };
        await _sessions.SaveConflictsAsync([decided], ct);

        var open = (await _sessions.ListConflictsAsync(session.SessionId, ct)).Count(c => c.State != ConflictState.Resolved);
        var updated = session with
        {
            ConflictsOpen = open,
            FieldsApplied = session.FieldsApplied + (wrote ? 1 : 0),
        };
        await _sessions.SaveSessionAsync(updated, ct);

        // Values go into the audit entry by hash, never as plaintext: the target may be personal data (doc 76 section 6.9).
        await AppendAsync(decidedBy, onBehalfOf, ReimportAuditKinds.ConflictDecided, now, ct,
            ("session", conflict.SessionId.ToString("D")), ("conflict", conflictId.ToString("D")),
            ("target_kind", conflict.TargetKind), ("target_id", conflict.TargetId), ("field", conflict.Field),
            ("choice", decision.Choice.ToString()), ("ours_hash", Hash(conflict.Ours)), ("theirs_hash", Hash(conflict.Theirs)),
            ("applied_hash", wrote ? Hash(value) : string.Empty));

        if (open == 0)
        {
            await CompleteIfDoneAsync(updated, decidedBy, ct);
        }

        return new ConflictDecisionResult(ConflictDecisionOutcome.Applied, decided);
    }

    private async ValueTask<ReimportSession> CommitPendingAsync(ReimportSession session, Principal by, CancellationToken ct)
    {
        session = session with { State = ReimportSessionState.Committing };
        await _sessions.SaveSessionAsync(session, ct);

        var pending = (await _sessions.ListPendingAsync(session.SessionId, ct)).ToList();
        var attribution = new ReimportAttribution(session.SessionId);
        var batchItems = 0;
        var batchFields = 0;
        var applied = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        {
            for (var i = 0; i < pending.Count; i++)
            {
                var write = pending[i];
                if (write.Applied)
                {
                    continue;
                }

                if (!_targets.TryGetValue(write.TargetKind, out var target))
                {
                    return await FailAsync(session, pending, ct);
                }

                var result = await target.ApplyAsync(write.TargetId, write.Fields, by, attribution, ct);
                if (!result.Ok)
                {
                    session = session with
                    {
                        Rejected = [.. session.Rejected, new RejectedField(write.TargetKind, write.TargetId, "*", null, result.ErrorCode ?? "write refused")],
                    };
                    return await FailAsync(session, pending, ct);
                }

                pending[i] = write with { Applied = true };
                applied += write.Fields.Count;
                batchItems++;
                batchFields += write.Fields.Count;
                var line = Encoding.UTF8.GetBytes(write.TargetKind + "\n" + write.TargetId + "\n" + string.Join(',', write.Fields.Keys.Order(StringComparer.Ordinal)) + "\n");
                hash.AppendData(line);
            }
        }

        await _sessions.SavePendingAsync(session.SessionId, pending, ct);
        if (batchItems > 0)
        {
            await AppendAsync(by, null, ReimportAuditKinds.CommitBatch, _time.GetUtcNow(), ct,
                ("session", session.SessionId.ToString("D")), ("items", batchItems), ("fields", batchFields),
                ("batch_hash", Convert.ToHexStringLower(hash.GetHashAndReset())));
        }

        var open = (await _sessions.ListConflictsAsync(session.SessionId, ct)).Count(c => c.State != ConflictState.Resolved);
        session = session with
        {
            FieldsApplied = session.FieldsApplied + applied,
            ConflictsOpen = open,
            State = open == 0 ? ReimportSessionState.Complete : ReimportSessionState.AwaitingReview,
        };
        await _sessions.SaveSessionAsync(session, ct);
        return session;
    }

    private async ValueTask<ReimportSession> FailAsync(ReimportSession session, List<PendingWrite> pending, CancellationToken ct)
    {
        await _sessions.SavePendingAsync(session.SessionId, pending, ct);
        var failed = session with { State = ReimportSessionState.Failed, Error = ReimportErrors.WriteFailed };
        await _sessions.SaveSessionAsync(failed, ct);
        return failed;
    }

    private async ValueTask CompleteIfDoneAsync(ReimportSession session, Principal by, CancellationToken ct)
    {
        var pending = await _sessions.ListPendingAsync(session.SessionId, ct);
        if (pending.All(p => p.Applied))
        {
            await _sessions.SaveSessionAsync(session with { State = ReimportSessionState.Complete }, ct);
        }
        else
        {
            // Clean fields were held back (commit_clean_first off): write them now that no conflict is open.
            await CommitPendingAsync(session, by, ct);
        }
    }

    private async ValueTask<ReimportSession> ExpireIfDueAsync(ReimportSession session, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (session.ExpiresAt > now
            || session.State is ReimportSessionState.Abandoned or ReimportSessionState.Complete or ReimportSessionState.Failed)
        {
            return session;
        }

        var abandoned = session with { State = ReimportSessionState.Abandoned };
        await _sessions.SaveSessionAsync(abandoned, ct);
        await AppendAsync(session.SubmittedBy, null, ReimportAuditKinds.SessionAbandoned, now, ct,
            ("session", session.SessionId.ToString("D")), ("conflicts_open", session.ConflictsOpen));
        return abandoned;
    }

    private ValueTask AppendAsync(Principal actor, Principal? onBehalfOf, string kind, DateTimeOffset at, CancellationToken ct, params (string Key, object Value)[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in payload.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                switch (value)
                {
                    case int i:
                        writer.WriteNumber(key, i);
                        break;
                    case long l:
                        writer.WriteNumber(key, l);
                        break;
                    default:
                        writer.WriteString(key, value.ToString());
                        break;
                }
            }

            writer.WriteEndObject();
        }

        var entry = new AuditEntry(at, actor.ToString(), kind, Encoding.UTF8.GetString(stream.ToArray()), onBehalfOf?.ToString());
        return new ValueTask(_audit.AppendAsync(entry, ct));
    }

    private static string Hash(string? value) =>
        value is null ? "null" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
