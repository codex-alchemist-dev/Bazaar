using System.Globalization;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.GcPing;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>
/// The visible half of a resume and of a hand-back (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]; owner ruling 2026-12-12: GCs are visual,
/// agents and the system speak in the chat). Each call posts one message in the card's origin chat. Neither message mentions the agent: the resume wake is
/// the inbox item, and a mention would wake the agent a second time.
/// </summary>
public interface IReviveNotices
{
    /// <summary>Says in the card's chat that the owner is being woken for resume number <paramref name="n"/>.</summary>
    Task ResumeAsync(ReviveCard card, int n, TimeSpan idleFor, CancellationToken ct);

    /// <summary>Says in the card's chat that the card went back to Ready, and why.</summary>
    Task HandBackAsync(ReviveCard card, int resumes, string reason, CancellationToken ct);
}

/// <summary>The production notices, posted through <see cref="IGcPinger"/> as the system principal, sealed under the card owner's key. A card with no origin chat gets no line.</summary>
public sealed class GcReviveNotices(IGcPinger pinger, IAgentStore agents) : IReviveNotices
{
    /// <inheritdoc />
    public async Task ResumeAsync(ReviveCard card, int n, TimeSpan idleFor, CancellationToken ct)
    {
        if (card.OriginGcId is not { } gc)
        {
            return;
        }

        var name = await NameAsync(card.OwnerAgentId, ct).ConfigureAwait(false);
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Card \"{card.Title}\" (card {card.TaskId:D}) has sat In progress with {name} for {(int)idleFor.TotalMinutes} minutes with nothing queued, so {name} is being woken to carry on or say what blocks it (resume {n}).");
        await pinger.PostAsync(gc, card.OwnerAgentId, "revive:resume:" + card.TaskId.ToString("D") + ":" + n.ToString(CultureInfo.InvariantCulture), [PingPart.Text(text)], ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task HandBackAsync(ReviveCard card, int resumes, string reason, CancellationToken ct)
    {
        if (card.OriginGcId is not { } gc)
        {
            return;
        }

        var name = await NameAsync(card.OwnerAgentId, ct).ConfigureAwait(false);
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Card \"{card.Title}\" (card {card.TaskId:D}) is back in Ready, {reason} ({resumes} resumes). {name} is not offered it again for now, and dispatch will offer it to someone else.");
        await pinger.PostAsync(gc, card.OwnerAgentId, "revive:handback:" + card.TaskId.ToString("D") + ":" + card.Version.ToString(CultureInfo.InvariantCulture), [PingPart.Text(text)], ct).ConfigureAwait(false);
    }

    private async Task<string> NameAsync(Guid agentId, CancellationToken ct) =>
        (await agents.GetListingAsync(agentId, ct).ConfigureAwait(false))?.Name ?? "the owner";
}
