using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.RyuseiFuda.Orrery;
using Bazaar.Client.RyuseiFuda.Workday;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>One card on the board. <see cref="IsBlocked"/> is the derived Blocked marking, not a column.</summary>
public sealed record KanbanCard(Guid Id, string Title, bool IsBlocked)
{
    /// <summary>The accountable member, or null when the card has no owner.</summary>
    public KanbanCardOwner? Owner { get; init; }

    /// <summary>When the card was created, for its age on the board, or null when the model does not say.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>How many attachments the card holds; 0 when none or when the model does not say.</summary>
    public int AttachmentCount { get; init; }

    /// <summary>The card's pull request, or null when it has none.</summary>
    public KanbanCardPullRequest? PullRequest { get; init; }
}

/// <summary>
/// A card's owner as the board shows it: a display name, or null when the model does not give one, and the member's index in the hue
/// family (doc 101 section 1.1: the card stripe and the avatar ring take the member's hue).
/// </summary>
public sealed record KanbanCardOwner(Guid Id, string? Name, int Hue);

/// <summary>A card's pull request: its number and its state, one of <c>open</c>, <c>draft</c>, <c>merged</c> or <c>closed</c>.</summary>
public sealed record KanbanCardPullRequest(int Number, string State);

/// <summary>One column in the fixed board order.</summary>
public sealed record KanbanColumn(string Name, IReadOnlyList<KanbanCard> Cards);

/// <summary>
/// Kanban board pane (doc 12). Model: the server's board snapshot, the same shape as <c>KanbanBoardSnapshot</c>:
/// <c>{ "projectId", "cards": [ { "id", "title", "state", "ownerAgentId", "unfinishedBlockerIds", "blockerTitles" } ] }</c>.
/// Ids are Guid strings and states are <c>backlog</c>, <c>ready</c>, <c>in_progress</c>, <c>review</c> or <c>done</c>.
/// A card with a missing field, a bad id or any other state is left out and counted in <see cref="SkippedTaskCount"/>.
/// A card may carry an optional <c>triggers</c> array of RyuseiFuda micro triggers (doc 38, layer 1 chips):
/// <c>{ "id", "kind", "state", "nextFire", "purpose" }</c>. A malformed chip is left out; the card stays.
/// A card may also carry optional display fields (doc 100 section 4 "Board"): <c>ownerName</c> and <c>ownerHue</c> for the owner's
/// avatar and stripe, <c>createdAt</c> (ISO 8601) for its age, <c>attachmentCount</c>, and <c>pullRequest</c>
/// (<c>{ "number", "state" }</c>, the state in any case). A missing or malformed display field is left out; the card stays. An owner
/// without a name has a null <see cref="KanbanCardOwner.Name"/>, and without a hue takes one from its id.
/// </summary>
public sealed class KanbanPaneViewModel : IPaneViewModel
{
    private static readonly string[] _states = ["backlog", "ready", "in_progress", "review", "done"];

    private static readonly string[] _pullRequestStates = ["open", "draft", "merged", "closed"];

    private readonly Dictionary<Guid, IReadOnlyList<RyuseiTaskChip>> _chips = [];
    private readonly Dictionary<Guid, KanbanCard> _details = [];

    /// <param name="descriptor">The board pane descriptor, with the board snapshot as its model.</param>
    /// <param name="triggersByTask">
    /// The owner's live chips by task id, from <see cref="RyuseiChipRules.ByTask"/>. When given, these are the chips shown on each
    /// card, and any <c>triggers</c> array in the snapshot is ignored. When null, the snapshot's array is read as before.
    /// </param>
    /// <param name="clock">The clock card ages are measured against; the system clock when null.</param>
    public KanbanPaneViewModel(
        PaneDescriptor descriptor,
        IReadOnlyDictionary<Guid, IReadOnlyList<RyuseiTaskChip>>? triggersByTask = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = descriptor.Title;
        Clock = clock ?? TimeProvider.System;

        var cards = new List<KanbanBoardCard>();
        var skipped = 0;
        foreach (var element in PaneValues.Array(descriptor.Model, "cards").EnumerateArray())
        {
            if (TryCard(element, out var card))
            {
                cards.Add(card);
                _details[card.Id] = ReadDetails(element, card);
                _chips[card.Id] = triggersByTask is null
                    ? RyuseiChipRules.Visible(ReadChips(element))
                    : triggersByTask.TryGetValue(card.Id, out var joined) ? joined : [];
            }
            else
            {
                skipped++;
            }
        }

        // The board does the Blocked derivation and the column order; the pane only reads its result.
        var board = KanbanBoardMapping.ToBoard(new KanbanBoardSnapshot(Guid.Empty, cards));
        Columns = board.Columns
            .Select(column => new KanbanColumn(
                column.Title,
                column.Cards.Select(card => _details[card.Id] with { Title = card.Title, IsBlocked = card.Blocked }).ToList()))
            .ToArray();
        SkippedTaskCount = skipped;
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>The clock card ages are measured against.</summary>
    public TimeProvider Clock { get; }

    /// <summary>All five columns, always in board order, even when empty.</summary>
    public IReadOnlyList<KanbanColumn> Columns { get; }

    /// <summary>Cards left out because a field was missing or malformed, or their state was not one of the five.</summary>
    public int SkippedTaskCount { get; }

    /// <summary>The live trigger chips of one card (active and paused only), or none when the card has none.</summary>
    public IReadOnlyList<RyuseiTaskChip> ChipsFor(Guid cardId) =>
        _chips.TryGetValue(cardId, out var chips) ? chips : [];

    /// <summary>The card with its optional display fields. A missing or malformed field is left at its default.</summary>
    private static KanbanCard ReadDetails(JsonElement element, KanbanBoardCard card)
    {
        KanbanCardOwner? owner = null;
        if (card.OwnerAgentId is { } ownerId)
        {
            string? name = TryText(element, "ownerName", out var given) ? given : null;
            var hue = element.TryGetProperty("ownerHue", out var hueElement) && hueElement.ValueKind == JsonValueKind.Number &&
                      hueElement.TryGetInt32(out var parsedHue) && parsedHue >= 0
                ? parsedHue
                : HueOf(ownerId);
            owner = new KanbanCardOwner(ownerId, name, hue);
        }

        DateTimeOffset? createdAt = null;
        if (TryText(element, "createdAt", out var created) &&
            DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedCreated))
        {
            createdAt = parsedCreated;
        }

        var attachments = element.TryGetProperty("attachmentCount", out var count) && count.ValueKind == JsonValueKind.Number &&
                          count.TryGetInt32(out var parsedCount) && parsedCount > 0
            ? parsedCount
            : 0;

        KanbanCardPullRequest? pullRequest = null;
        if (element.TryGetProperty("pullRequest", out var pr) && pr.ValueKind == JsonValueKind.Object &&
            pr.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number &&
            number.TryGetInt32(out var parsedNumber) && parsedNumber > 0 &&
            TryText(pr, "state", out var state) && Array.IndexOf(_pullRequestStates, state.ToLowerInvariant()) >= 0)
        {
            pullRequest = new KanbanCardPullRequest(parsedNumber, state.ToLowerInvariant());
        }

        return new KanbanCard(card.Id, card.Title, IsBlocked: false)
        {
            Owner = owner,
            CreatedAt = createdAt,
            AttachmentCount = attachments,
            PullRequest = pullRequest,
        };
    }

    /// <summary>A stable hue for an owner the model gives no hue: the member's one hue, as the chat and the rail draw it.</summary>
    internal static int HueOf(Guid ownerId) => Bazaar.Client.Abstractions.MemberHue.IndexOf(ownerId);

    /// <summary>Reads the optional <c>triggers</c> array. A missing array reads as empty; a bad chip is left out.</summary>
    private static List<RyuseiTaskChip> ReadChips(JsonElement card)
    {
        var chips = new List<RyuseiTaskChip>();
        if (!card.TryGetProperty("triggers", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return chips;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (TryChip(element, out var chip))
            {
                chips.Add(chip);
            }
        }

        return chips;
    }

    private static bool TryChip(JsonElement element, out RyuseiTaskChip chip)
    {
        chip = null!;
        if (element.ValueKind != JsonValueKind.Object ||
            !TryText(element, "id", out var id) ||
            !TryText(element, "kind", out var kind) ||
            !TryText(element, "state", out var state) ||
            !TryText(element, "purpose", out var purpose))
        {
            return false;
        }

        DateTimeOffset? nextFire = null;
        if (element.TryGetProperty("nextFire", out var fire) && fire.ValueKind != JsonValueKind.Null)
        {
            if (fire.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(fire.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return false;
            }

            nextFire = parsed;
        }

        chip = new RyuseiTaskChip(id, kind, state, nextFire, purpose);
        return true;
    }

    private static bool TryText(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryCard(JsonElement element, out KanbanBoardCard card)
    {
        card = null!;
        if (element.ValueKind != JsonValueKind.Object ||
            !TryGuid(element, "id", out var id) ||
            !element.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
            !element.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String ||
            Array.IndexOf(_states, state.GetString()) < 0)
        {
            return false;
        }

        Guid? owner = null;
        if (element.TryGetProperty("ownerAgentId", out var ownerElement) && ownerElement.ValueKind != JsonValueKind.Null)
        {
            if (ownerElement.ValueKind != JsonValueKind.String || !Guid.TryParse(ownerElement.GetString(), out var parsed))
            {
                return false;
            }

            owner = parsed;
        }

        if (!TryGuidArray(element, "unfinishedBlockerIds", out var blockers) ||
            !TryStringArray(element, "blockerTitles", out var blockerTitles))
        {
            return false;
        }

        card = new KanbanBoardCard(id, title.GetString()!, state.GetString()!, owner, blockers, blockerTitles);
        return true;
    }

    private static bool TryGuid(JsonElement element, string name, out Guid value)
    {
        value = default;
        return element.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.String &&
               Guid.TryParse(property.GetString(), out value);
    }

    /// <summary>A missing array reads as empty; a present one must hold only Guid strings.</summary>
    private static bool TryGuidArray(JsonElement element, string name, out IReadOnlyList<Guid> values)
    {
        var result = new List<Guid>();
        values = result;
        if (!element.TryGetProperty(name, out var array))
        {
            return true;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
            {
                return false;
            }

            result.Add(id);
        }

        return true;
    }

    /// <summary>A missing array reads as empty; a present one must hold only strings.</summary>
    private static bool TryStringArray(JsonElement element, string name, out IReadOnlyList<string> values)
    {
        var result = new List<string>();
        values = result;
        if (!element.TryGetProperty(name, out var array))
        {
            return true;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            result.Add(item.GetString()!);
        }

        return true;
    }
}
