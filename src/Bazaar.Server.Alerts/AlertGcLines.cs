using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.Alerts;

/// <summary>Settings the GC lines read (docs/design/96 section 11). The host bridges <c>alerts.gc.min_lines_between</c> to it.</summary>
public sealed record AlertGcOptions(int MinLinesBetween = 20, string DefaultGc = "general");

/// <summary>
/// Posts alert lines into GCs (docs/design/96 section 7). A line is one append-only <c>system</c> event whose payload kind is
/// <c>alert.*</c> and that carries identifiers only: the client builds the text from the ids. It goes to the subject's own GC (the
/// producer's <c>gc</c> id), else the general GC, else nowhere. The lowest tier never posts. Reminders hold off in a busy GC: fewer
/// than <see cref="AlertGcOptions.MinLinesBetween"/> messages since the last alert line skips this reminder, and the next one follows
/// the tier's own interval. A resolved alert posts exactly one closing line. Mentions go only to the owning agent or human.
/// </summary>
public sealed class AlertGcLines(
    IGcLogWriter writer,
    AlertTierRegistry tiers,
    IGeneralGcReader? general = null,
    IGcLogReader? reader = null,
    AlertGcOptions? options = null,
    IAlertPolicyProvider? policies = null) : IAlertSubscriber, IAlertReminderSink
{
    /// <summary>The system author of alert lines.</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-0000000096a1");

    private static readonly HashSet<string> _postedKinds = new(StringComparer.Ordinal) { "opened", "raised", "escalated", "acknowledged", "resolved" };

    private volatile AlertGcOptions _options = options ?? new AlertGcOptions();
    private readonly ConcurrentDictionary<Guid, long> _lastLineSeq = new();

    /// <summary>Swaps the busy-GC rule; the settings bridge calls it when <c>alerts.gc.min_lines_between</c> changes.</summary>
    public void UpdateOptions(AlertGcOptions options) => _options = options ?? throw new ArgumentNullException(nameof(options));

    public async ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentNullException.ThrowIfNull(change);
        if (!_postedKinds.Contains(change.Kind) || !Posts(alert))
        {
            return;
        }

        if (await ResolveGcAsync(alert.PayloadIds.GetValueOrDefault(AlertReminderSweep.GcPayloadKey), ct).ConfigureAwait(false) is not { } gc)
        {
            return;
        }

        var request = Request(gc, "alert." + change.Kind, [alert], $"alert:{alert.AlertId:N}:{change.Kind}:{change.At.UtcTicks}");
        await AppendAsync(gc, request, ct).ConfigureAwait(false);
    }

    public async ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        var postable = alerts.Where(Posts).ToList();
        if (postable.Count == 0 || await ResolveGcAsync(line.Target, ct).ConfigureAwait(false) is not { } gc)
        {
            return;
        }

        // Busy GC: an active conversation does not get a reminder under every message. The top tier is never held back.
        if (!postable.Any(a => tiers.IsTop(a.TierKey)) && await IsBusyAsync(gc, ct).ConfigureAwait(false))
        {
            return;
        }

        var minute = postable.Max(a => a.NextReminderAt ?? a.OpenedAt).UtcTicks / TimeSpan.TicksPerMinute;
        var id = line.IsSummary
            ? $"alert-summary:{gc:N}:{minute}"
            : $"alert:{postable[0].AlertId:N}:reminder:{postable[0].ReminderCount}";
        var request = Request(gc, line.IsSummary ? "alert.summary" : "alert.reminder", postable, id);
        await AppendAsync(gc, request, ct).ConfigureAwait(false);
    }

    /// <summary>The lowest tier never posts, and a tier whose policy leaves out the <c>gc</c> channel posts nothing (doc 96 section 11).</summary>
    private bool Posts(AlertRecord a) =>
        tiers.Get(a.TierKey).Rank > tiers.Tiers[0].Rank
        && (policies?.PolicyFor(a.TierKey).Channels is not { } channels || channels.Contains(AlertDefaultPolicies.Gc, StringComparer.Ordinal));

    private async ValueTask<Guid?> ResolveGcAsync(string? gcId, CancellationToken ct)
    {
        if (Guid.TryParse(gcId, out var own))
        {
            return own;
        }

        // Only the general GC can be resolved today; another alerts.default_gc type has no reader yet, so such lines go to the pane only.
        return general is null || !string.Equals(_options.DefaultGc, "general", StringComparison.Ordinal) ? null : await general.GetGeneralGcIdAsync(ct).ConfigureAwait(false);
    }

    private async ValueTask<bool> IsBusyAsync(Guid gc, CancellationToken ct)
    {
        if (reader is null || !_lastLineSeq.TryGetValue(gc, out var last))
        {
            return false;
        }

        return await reader.GetHeadSeqAsync(gc, ct).ConfigureAwait(false) - last < _options.MinLinesBetween;
    }

    private async ValueTask AppendAsync(Guid gc, AppendRequest request, CancellationToken ct)
    {
        var result = await writer.AppendAsync(request, ct).ConfigureAwait(false);
        _lastLineSeq.AddOrUpdate(gc, result.Seq, (_, old) => Math.Max(old, result.Seq));
    }

    private AppendRequest Request(Guid gc, string kind, IReadOnlyList<AlertRecord> alerts, string clientMsgId) =>
        new(gc, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, clientMsgId)
        {
            PayloadJson = Payload(kind, alerts),
            Mentions = alerts.Where(a => tiers.Get(a.TierKey).Rank > tiers.Tiers[0].Rank)
                .Select(a => Guid.TryParse(a.SubjectOwnerId, out var g) ? g : (Guid?)null)
                .OfType<Guid>().Distinct().ToList(),
        };

    private static string Payload(string kind, IReadOnlyList<AlertRecord> alerts)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("kind", kind);
            w.WriteStartArray("alerts");
            foreach (var a in alerts)
            {
                w.WriteStartObject();
                w.WriteString("id", a.AlertId);
                w.WriteString("producer", a.Producer);
                w.WriteString("alert_kind", a.Kind);
                w.WriteString("tier", a.TierKey);
                w.WriteString("state", a.State.ToString());
                w.WriteString("subject", a.SubjectRef);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
