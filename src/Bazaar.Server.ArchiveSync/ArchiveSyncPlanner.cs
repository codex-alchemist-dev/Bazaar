using System.Globalization;
using System.Text;

namespace Bazaar.Server.ArchiveSync;

/// <summary>
/// The three-way sync planner (doc 76 section 9.3 item 4), pure. Base is the last confirmed manifest of the child (stored locally), ours
/// is the local source of truth, theirs is the child's listing. Rules per object key:
/// missing remotely: upload. Present and equal: nothing. Present remotely and unchanged against base while local changed: upload.
/// Changed remotely (drift): flagged and never overwritten. Extra remotely (the sync never uploaded it): left alone and reported.
/// A pruned local object is deleted remotely only when <c>archive_sync.mirror_deletions</c> is on, only if the sync uploaded it, and only
/// if the remote copy is still the one it uploaded; a changed remote copy is flagged instead. With mirroring off, a pruned object that
/// has stayed past the erasure window is reported so the operator can act (doc 33 Conflict 8).
/// </summary>
public static class ArchiveSyncPlanner
{
    /// <summary>Plans one child.</summary>
    public static SyncPlan Plan(
        string targetId, IReadOnlyList<ArchiveObject> local, IReadOnlyList<ManifestEntry> baseline, IReadOnlyList<ArchiveObject> remote,
        IArchiveSyncSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(settings);

        var l = local.ToDictionary(o => o.Key, o => o.Sha256, StringComparer.Ordinal);
        var b = baseline.ToDictionary(e => e.ObjectKey, e => e, StringComparer.Ordinal);
        var r = remote.ToDictionary(o => o.Key, o => o.Sha256, StringComparer.Ordinal);
        var actions = new List<PlannedAction>();

        foreach (var key in l.Keys.Union(b.Keys).Union(r.Keys).Order(StringComparer.Ordinal))
        {
            l.TryGetValue(key, out var ls);
            r.TryGetValue(key, out var rs);
            var bs = b.TryGetValue(key, out var entry) ? entry.Sha256 : null;

            PlannedAction At(SyncActionKind kind) => new(kind, key, bs, ls, rs);
            PlannedAction? Drift() => settings.DriftPolicy == DriftPolicy.Flag ? At(SyncActionKind.FlagDrift) : null;

            PlannedAction? action;
            if (ls is not null)
            {
                action = rs is null ? At(SyncActionKind.Upload)
                    : string.Equals(rs, ls, StringComparison.Ordinal) ? null
                    : bs is not null && string.Equals(rs, bs, StringComparison.Ordinal) ? At(SyncActionKind.Upload)
                    : Drift();
            }
            else if (rs is null)
            {
                action = null; // gone on both sides: only a stale manifest row remains
            }
            else if (bs is null)
            {
                action = At(SyncActionKind.ReportExtra);
            }
            else if (!string.Equals(rs, bs, StringComparison.Ordinal))
            {
                action = Drift(); // pruned locally but changed remotely: never delete data the sync did not write
            }
            else if (settings.MirrorDeletions)
            {
                action = At(SyncActionKind.Delete);
            }
            else
            {
                action = now - entry!.ConfirmedAt > settings.ErasureWindow ? At(SyncActionKind.ReportRetentionBeyondWindow) : null;
            }

            if (action is not null)
            {
                actions.Add(action);
            }
        }

        return new SyncPlan(targetId, actions);
    }
}

/// <summary>External object names: date plus a short content hash suffix, so two uploads never collide (doc 76 section 9.3 item 7).</summary>
public static class ArchiveNaming
{
    /// <summary>Length of the hash suffix in hex characters.</summary>
    public const int HashSuffixLength = 8;

    /// <summary>
    /// <c>name.ext</c> becomes <c>name-yyyyMMdd-hash8.ext</c>. Path separators and control characters in the logical name are replaced,
    /// so the result is one flat object key.
    /// </summary>
    public static string ExternalName(string logicalName, DateTimeOffset date, string sha256Hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Hex);
        if (sha256Hex.Length < HashSuffixLength)
        {
            throw new ArgumentException("The hash is too short for a suffix.", nameof(sha256Hex));
        }

        var clean = new StringBuilder(logicalName.Length);
        foreach (var c in logicalName)
        {
            clean.Append(c is '/' or '\\' or ':' || char.IsControl(c) ? '_' : c);
        }

        var name = clean.ToString();
        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, string.Empty);
        return string.Create(CultureInfo.InvariantCulture, $"{stem}-{date.UtcDateTime:yyyyMMdd}-{sha256Hex[..HashSuffixLength].ToLowerInvariant()}{ext}");
    }
}
