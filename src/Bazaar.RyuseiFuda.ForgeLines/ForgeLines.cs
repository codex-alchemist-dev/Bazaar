using System.Globalization;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.GcPing;

namespace Bazaar.RyuseiFuda.ForgeLines;

/// <summary>Says one line in a card's chat. The seam keeps the observers testable without a database.</summary>
public interface IForgeLinePoster
{
    /// <summary>Posts <paramref name="text"/> in <paramref name="gcId"/>, sealed under <paramref name="sealAsAgentId"/>. A repeated <paramref name="key"/> writes nothing.</summary>
    Task PostAsync(Guid gcId, Guid sealAsAgentId, string key, string text, CancellationToken ct);
}

/// <summary>The production poster, through the one visible-line poster (<see cref="IGcPinger"/>). No pinger (a host without <c>gc-ping</c>) means no line.</summary>
/// <param name="pinger">Resolves the pinger on use, or null.</param>
public sealed class GcForgeLinePoster(Func<IGcPinger?> pinger) : IForgeLinePoster
{
    /// <inheritdoc />
    public async Task PostAsync(Guid gcId, Guid sealAsAgentId, string key, string text, CancellationToken ct)
    {
        if (pinger() is { } p)
        {
            await p.PostAsync(gcId, sealAsAgentId, key, [PingPart.Text(text)], ct).ConfigureAwait(false);
        }
    }
}

/// <summary>What the observers need from the board: a card and its pull request links.</summary>
public interface IForgeLineCards
{
    /// <summary>The card's title, origin chat and owner, or null when it is unknown.</summary>
    Task<ForgeLineCard?> FindAsync(Guid taskId, CancellationToken ct);

    /// <summary>The card's <c>pr</c> link references (<c>owner/repo#number</c>).</summary>
    Task<IReadOnlyList<string>> PrLinksAsync(Guid taskId, CancellationToken ct);
}

/// <summary>A card as the lines see it.</summary>
public sealed record ForgeLineCard(Guid Id, string Title, Guid OriginGcId, Guid? OwnerAgentId, long Version);

/// <summary>The board side over <see cref="TaskService"/>.</summary>
/// <param name="tasks">Resolves the task service on use, so no dependency cycle forms.</param>
public sealed class TaskServiceForgeLineCards(Func<TaskService> tasks) : IForgeLineCards
{
    /// <inheritdoc />
    public async Task<ForgeLineCard?> FindAsync(Guid taskId, CancellationToken ct) =>
        await tasks().GetTaskAsync(taskId, ct).ConfigureAwait(false) is { } t ? new ForgeLineCard(t.Id, t.Title, t.OriginGcId, t.OwnerAgentId, t.Version) : null;

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> PrLinksAsync(Guid taskId, CancellationToken ct) =>
        [.. (await tasks().ListLinksAsync(taskId, ct).ConfigureAwait(false)).Where(static l => l.Kind == TaskLinkKind.Pr).Select(static l => l.Ref)];
}

/// <summary>
/// The first line: a draft pull request was opened from a card's branch (docs/design/12, "Forge steps in the card's chat" [PROPOSED]). The card
/// comes from the branch name <c>agent/&lt;task id&gt;</c> as for the links; any other branch, a card with no chat and a repeat post nothing.
/// </summary>
public sealed class ForgeDraftPrLine(IForgeLineCards cards, IForgeLinePoster poster) : IDraftPrObserver
{
    private const string _prefix = "agent/";

    /// <inheritdoc />
    public async Task OnDraftPrAsync(string agentId, string branch, int number, string url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(url);
        if (!branch.StartsWith(_prefix, StringComparison.Ordinal) || branch.Length - _prefix.Length != 32
            || !Guid.TryParseExact(branch[_prefix.Length..], "N", out var taskId) || !Guid.TryParse(agentId, out var agent))
        {
            return;
        }

        if (await cards.FindAsync(taskId, cancellationToken).ConfigureAwait(false) is not { } card)
        {
            return;
        }

        var reference = PrReference(url, number) ?? "#" + number.ToString(CultureInfo.InvariantCulture);
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Draft pull request {reference} opened for card \"{card.Title}\" (card {card.Id:D}) from branch {branch}: {url}");
        await poster.PostAsync(card.OriginGcId, agent, $"forge:opened:{card.Id:D}:{number.ToString(CultureInfo.InvariantCulture)}", text, cancellationToken).ConfigureAwait(false);
    }

    internal static string? PrReference(string url, int number)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 4 && segments[^2] == "pull" ? $"{segments[^4]}/{segments[^3]}#{number.ToString(CultureInfo.InvariantCulture)}" : null;
    }
}

/// <summary>
/// The second and third lines: a card entered Review (the owner is asked to review), and a card went Done because its pull request merged
/// (the reason <c>pull request merged: owner/repo#number</c> is the one <c>TaskService.PrMergedAsync</c> writes). Any other move says nothing.
/// </summary>
public sealed class ForgeTransitionLines(IForgeLineCards cards, IForgeLinePoster poster) : IKanbanTransitionObserver
{
    private const string _mergedPrefix = "pull request merged: ";

    /// <inheritdoc />
    public async Task OnTransitionAsync(KanbanTransitionNotice notice, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var review = string.Equals(notice.To, "review", StringComparison.Ordinal);
        var merged = string.Equals(notice.To, "done", StringComparison.Ordinal) && notice.Reason is { } r && r.StartsWith(_mergedPrefix, StringComparison.Ordinal);
        if (!review && !merged)
        {
            return;
        }

        if (await cards.FindAsync(notice.TaskId, ct).ConfigureAwait(false) is not { OwnerAgentId: { } owner })
        {
            return;
        }

        var seq = notice.EventSeq.ToString(CultureInfo.InvariantCulture);
        if (merged)
        {
            var text = string.Create(
                CultureInfo.InvariantCulture,
                $"Pull request {notice.Reason![_mergedPrefix.Length..]} was merged, so card \"{notice.Title}\" (card {notice.TaskId:D}) is Done.");
            await poster.PostAsync(notice.OriginGcId, owner, $"forge:merged:{notice.TaskId:D}:{seq}", text, ct).ConfigureAwait(false);
            return;
        }

        var links = await cards.PrLinksAsync(notice.TaskId, ct).ConfigureAwait(false);
        var pr = links.Count > 0 ? $" with pull request {string.Join(", ", links)}" : string.Empty;
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"Review requested: card \"{notice.Title}\" (card {notice.TaskId:D}) is in Review{pr}. The owner reviews and merges it from the client.");
        await poster.PostAsync(notice.OriginGcId, owner, $"forge:review:{notice.TaskId:D}:{seq}", line, ct).ConfigureAwait(false);
    }
}
