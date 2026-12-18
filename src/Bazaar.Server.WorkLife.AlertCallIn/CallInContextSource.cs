using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Alerts;

namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>
/// Puts the call-in into the inbox section of the turn it woke (docs/design/09, "Red-alert call-in"). The text names the alert by its ids
/// and kind token only, never alert content (doc 96 section 5), and says what the call-in allows: this alert, this turn, then rest.
/// </summary>
public sealed class CallInContextSource(IAlertStore alerts) : IContextSource
{
    /// <inheritdoc />
    public int Order => ContextSourceOrder.GcBackread + 5;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InboxRefs is not { Count: > 0 } refs)
        {
            return [];
        }

        var items = new List<ContextSourceItem>();
        foreach (var item in refs.Where(r => r.Kind == InboxKind.AlertCallIn))
        {
            if (item.SourceRef is not { } sourceRef
                || !sourceRef.StartsWith("alert:", StringComparison.Ordinal)
                || sourceRef.Length < "alert:".Length + 32
                || !Guid.TryParseExact(sourceRef.AsSpan("alert:".Length, 32), "N", out var alertId))
            {
                continue;
            }

            var alert = await alerts.GetAsync(alertId, cancellationToken).ConfigureAwait(false);
            var what = alert is null
                ? $"Red alert {alertId:D} (no longer on record)."
                : $"Red alert {alertId:D} ({alert.Kind} from {alert.Producer}, subject {alert.SubjectRef}, state {alert.State}), raised again and still unanswered.";
            items.Add(new ContextSourceItem(
                alertId.ToString("D"), "alert_callin",
                request.Profile == HarnessProfile.Freehand
                    ? $"{what} You are called in outside your shift for this alert only."
                    : $"{what} You are called in outside your shift for this alert only. Look into it, say in the group chat what you found or did, and acknowledge the alert if it is yours to answer. After this turn you rest again.",
                ContextSection.Inbox));
        }

        return items;
    }
}
