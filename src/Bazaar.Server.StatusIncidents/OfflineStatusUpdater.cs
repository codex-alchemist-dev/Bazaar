using System.Text.Json.Nodes;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The offline path behind <c>bazaar-admin status</c> (doc 77 section 7.4): with Postgres unreachable, a staff member posts an incident
/// update. It is journalled in the local cache, applied to the cached snapshot and republished to every sink from the cache; the
/// journal replays into the store when it returns, idempotently by record hash. Only a user holding <c>status.incident.publish</c> may
/// use it, and the text passes the same linter and schema checks as an online publish (the publisher runs them). The command-line
/// shell that calls this class is a host concern; this class is the logic.
/// </summary>
public sealed class OfflineStatusUpdater(
    StatusLocalCache cache,
    StatusAudit audit,
    SnapshotPublisher publisher,
    IStatusCapabilityChecker capabilities,
    IPublicTextLinter linter,
    IStatusOptionsProvider options,
    TimeProvider clock)
{
    public const string UpdateKind = "incident.update";

    /// <summary>Posts an update to an incident in the cached snapshot, or opens a new incident when <paramref name="incidentId"/> is null.</summary>
    public async ValueTask<IncidentResult> PostAsync(
        Guid? incidentId, string title, IncidentPhase phase, string message, IReadOnlyList<string> componentIds, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        foreach (var text in new[] { title, message })
        {
            var lint = await linter.LintAsync(text, ct).ConfigureAwait(false);
            if (!lint.Passed)
            {
                return new IncidentResult(IncidentOutcome.LintBlocked, Rules: [.. lint.Violations.Select(v => v.Rule)]);
            }
        }

        var bundle = await cache.LoadBundleAsync(ct).ConfigureAwait(false);
        var statusFile = bundle?.Files.FirstOrDefault(f => f.Path == "status.json");
        var cached = statusFile is null ? null : SnapshotJson.Read(statusFile.Bytes.Span);
        if (cached is null)
        {
            return new IncidentResult(IncidentOutcome.Unavailable);
        }

        var now = clock.GetUtcNow();
        var id = incidentId ?? Guid.NewGuid();
        var existing = cached.Incidents.FirstOrDefault(i => i.Id == id);
        if (incidentId is not null && existing is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        var update = new PublicIncidentUpdate(phase, message, now, false);
        var resolved = phase == IncidentPhase.Resolved ? now : existing?.ResolvedAt;
        var incident = existing is null
            ? new PublicIncident(id, title, phase, IncidentImpact.Major, now, resolved, componentIds, [update])
            : existing with { Phase = phase, ResolvedAt = resolved, Updates = [.. existing.Updates, update] };

        var opts = options.Current;
        var next = cached with
        {
            GeneratedAt = now,
            ValidUntil = now + TimeSpan.FromSeconds(opts.ValidForSeconds),
            Incidents = [.. cached.Incidents.Where(i => i.Id != id), incident],
        };

        var payload = new JsonObject
        {
            ["incident"] = id.ToString("D"),
            ["title"] = title,
            ["phase"] = SnapshotJson.PhaseName(phase),
            ["message"] = message,
            ["at"] = SnapshotJson.Time(now),
            ["components"] = new JsonArray([.. componentIds.Select(c => (JsonNode)JsonValue.Create(c)!)]),
        }.ToJsonString();
        // No transaction seam spans the local journal and the audit log, so the audit entry is appended first, in the same operation:
        // if it fails nothing is journalled; if the journal write then fails, the audit entry records an attempt that was not applied.
        await audit.AppendAsync(
            StatusAuditKinds.IncidentUpdate, actor,
            new Dictionary<string, string> { ["incident"] = id.ToString("D"), ["path"] = "offline", ["contentHash"] = ContentDigest(payload) }, ct)
            .ConfigureAwait(false);
        await cache.AppendJournalAsync(actor.ToString(), UpdateKind, payload, now, ct).ConfigureAwait(false);

        var report = await publisher.PublishSnapshotAsync(next, [], ct).ConfigureAwait(false);
        return report.Outcome switch
        {
            PublishOutcome.Published => new IncidentResult(IncidentOutcome.Ok),
            PublishOutcome.LintBlocked => new IncidentResult(IncidentOutcome.LintBlocked, Rules: report.Rules),
            _ => new IncidentResult(IncidentOutcome.Unavailable),
        };
    }

    private static string ContentDigest(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Replays unreplayed journal records into the incident store when it is back. Each record becomes a published incident (new) or
    /// a published update (existing), written at its recorded time; a record already in the store is skipped, so a replay is idempotent.
    /// </summary>
    public static ValueTask<int> ReplayAsync(StatusLocalCache cache, IStatusIncidentStore store, CancellationToken ct) =>
        cache.ReplayAsync(async (record, token) =>
        {
            if (record.Kind != UpdateKind)
            {
                return;
            }

            var p = JsonNode.Parse(record.Payload)!.AsObject();
            var id = Guid.Parse(p["incident"]!.GetValue<string>());
            var phase = Enum.Parse<IncidentPhase>(p["phase"]!.GetValue<string>(), ignoreCase: true);
            var message = p["message"]!.GetValue<string>();
            var at = record.At;
            var author = Principal.Parse(record.Actor);
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(message)));

            var incident = await store.GetIncidentAsync(id, token).ConfigureAwait(false);
            var updates = incident is null ? [] : await store.ListUpdatesAsync(id, token).ConfigureAwait(false);
            if (updates.Any(u => u.ContentHash == hash && u.CreatedAt == at))
            {
                return;
            }

            var components = (p["components"] as JsonArray ?? []).Select(c => c!.GetValue<string>()).ToList();
            var resolved = phase == IncidentPhase.Resolved;
            await store.SaveIncidentAsync(
                new StatusIncident(
                    id,
                    incident?.Title ?? p["title"]!.GetValue<string>(),
                    phase,
                    incident?.Impact ?? IncidentImpact.Major,
                    resolved ? IncidentState.Resolved : IncidentState.Published,
                    incident?.Origin ?? IncidentOrigin.User,
                    incident?.KodoIncidentRef,
                    incident?.CreatedBy ?? author,
                    incident?.CreatedAt ?? at,
                    incident?.PublishedAt ?? at,
                    resolved ? at : incident?.ResolvedAt,
                    incident?.ComponentIds ?? components),
                token).ConfigureAwait(false);
            await store.AppendUpdateAsync(
                new IncidentUpdate(id, (updates.Count == 0 ? 0 : updates.Max(u => u.Seq)) + 1, 1, phase, message, UpdateState.Published, author, at, hash),
                token).ConfigureAwait(false);
        }, ct);
}
