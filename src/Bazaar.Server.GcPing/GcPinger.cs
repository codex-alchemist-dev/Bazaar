using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.GcPing;

/// <summary>
/// The production <see cref="IGcPinger"/>. It builds the text and the mention spans from the parts (so no handle is parsed out of free
/// text), validates the spans with <see cref="MentionValidator"/> against the GC's active members, appends a <c>message</c> event
/// from the system principal, and writes the mention inbox rows the same way an agent post does.
/// </summary>
public sealed class GcPinger(IGcLogWriter writer, IGcBodyCodec codec, IGcMentionDirectory directory, IInboxRowWriter inbox) : IGcPinger
{
    /// <summary>The system author of pings. The nil id, as TaskService and the handover note use.</summary>
    public static readonly Guid SystemAuthorId = Guid.Empty;

    /// <inheritdoc />
    public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => directory.LoadAsync(gcId, ct);

    /// <inheritdoc />
    public async Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(parts);

        var roster = await directory.LoadAsync(gcId, ct).ConfigureAwait(false);
        var handles = roster.ActiveMembers.Where(m => !string.IsNullOrEmpty(m.Handle)).GroupBy(m => m.PrincipalId).ToDictionary(g => g.Key, g => g.First().Handle);
        var (text, spans, skipped) = Build(parts, handles);
        var active = roster.ActiveMembers.Select(m => m.PrincipalId).ToHashSet();
        var validation = MentionValidator.Validate(text, spans, active, roster.OwnerId, SystemAuthorId);
        var accepted = validation.Accepted.ToList();
        var body = await codec.SealAsync(sealAsAgentId, text, ct).ConfigureAwait(false);
        var request = new AppendRequest(gcId, GcEventKinds.Message, AuthorKind.System, SystemAuthorId, SourceTrust.System, key)
        {
            Message = body,
            Mentions = [.. accepted.Select(a => a.TargetPrincipalId).Distinct()],
        };
        var result = await writer.AppendAsync(request, ct).ConfigureAwait(false);
        var rows = InboxPlanner.PlanMentionInbox(new GcRecord(gcId, null, string.Empty, null), result.Seq, accepted, SystemAuthorId);
        if (rows.Count > 0)
        {
            await inbox.WriteAsync(rows, ct).ConfigureAwait(false);
        }

        var notMentioned = skipped.Concat(validation.Rejected.Select(r => r.Span.PrincipalId)).Distinct().ToList();
        return new PingResult(true, result.Duplicate, result.Seq, [.. rows.Select(r => r.PrincipalId)], notMentioned);
    }

    /// <inheritdoc />
    public async Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["action"] = "member_added",
            ["actor"] = SystemAuthorId.ToString("D"),
            ["principal"] = principalId.ToString("D"),
            ["role"] = "member",
        };
        var request = new AppendRequest(gcId, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, key)
        {
            Membership = new MembershipChange(principalId, "member", false),
            PayloadJson = payload.ToJsonString(),
        };
        try
        {
            await writer.AppendAsync(request, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is GcNotFoundException or GcArchivedException)
        {
            return false;
        }
    }

    /// <summary>Renders the parts: <c>@handle</c> and a span for each mentioned member with a handle, the fallback name for the rest.</summary>
    internal static (string Text, List<MentionSpan> Spans, List<Guid> Skipped) Build(IReadOnlyList<PingPart> parts, IReadOnlyDictionary<Guid, string> handles)
    {
        var sb = new StringBuilder();
        var spans = new List<MentionSpan>();
        var skipped = new List<Guid>();
        foreach (var part in parts)
        {
            switch (part)
            {
                case TextPart t:
                    sb.Append(t.Value);
                    break;
                case MentionPart m when handles.TryGetValue(m.PrincipalId, out var handle):
                    var token = "@" + handle;
                    spans.Add(new MentionSpan(sb.Length, token.Length, m.PrincipalId));
                    sb.Append(token);
                    break;
                case MentionPart m:
                    sb.Append(m.FallbackName);
                    skipped.Add(m.PrincipalId);
                    break;
                default:
                    break;
            }
        }

        return (sb.ToString(), spans, skipped);
    }
}
