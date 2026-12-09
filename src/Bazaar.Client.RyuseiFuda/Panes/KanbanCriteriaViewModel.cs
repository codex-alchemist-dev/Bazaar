using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>One criterion line: what must hold, whether it is met, and who says so.</summary>
public sealed record CriterionRow(string Text, IReadOnlyList<string> Steps, bool Passes, string Status, string Verification);

/// <summary>One card with its criteria and how many are met.</summary>
public sealed record CriteriaCardRow(Guid CardId, string Title, int Passed, IReadOnlyList<CriterionRow> Criteria)
{
    /// <summary>The count line, such as "2 of 3 met".</summary>
    public string Summary => string.Create(CultureInfo.InvariantCulture, $"{Passed} of {Criteria.Count} met");

    /// <summary>True when every criterion is met, which is what Review to Done needs.</summary>
    public bool AllMet => Passed == Criteria.Count;
}

/// <summary>
/// The acceptance criteria pane (pane kind <see cref="PaneKinds.RyuseiCriteria"/>, doc 12 "Acceptance contract and verifier-only pass flags"
/// [PROPOSED]). Model: the board snapshot the Kanban pane reads, <c>{ "projectId", "cards": [ { "id", "title" } ] }</c>, which names the
/// cards. <see cref="LoadAsync"/> reads the criteria through <see cref="IKanbanCriteriaClient"/>. The pane is read-only: it shows a pass
/// and who set it, and has no way to set one.
/// </summary>
public sealed class KanbanCriteriaViewModel : IPaneViewModel
{
    private const string _notConnected = "Criteria are not connected to a server.";

    private readonly IKanbanCriteriaClient? _client;
    private readonly Dictionary<Guid, string> _titles = [];

    /// <param name="descriptor">The pane descriptor, with the current board snapshot as its model.</param>
    /// <param name="client">The wire client, or null when the head has none (the pane then reports not connected).</param>
    public KanbanCriteriaViewModel(PaneDescriptor descriptor, IKanbanCriteriaClient? client = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = descriptor.Title;
        _client = client;

        if (descriptor.Model.ValueKind == JsonValueKind.Object)
        {
            if (descriptor.Model.TryGetProperty("projectId", out var project) && project.ValueKind == JsonValueKind.String &&
                Guid.TryParse(project.GetString(), CultureInfo.InvariantCulture, out var projectId) && projectId != Guid.Empty)
            {
                ProjectId = projectId;
            }

            if (descriptor.Model.TryGetProperty("cards", out var array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in array.EnumerateArray())
                {
                    if (element.ValueKind == JsonValueKind.Object &&
                        element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
                        Guid.TryParse(id.GetString(), CultureInfo.InvariantCulture, out var cardId) &&
                        element.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                    {
                        _titles[cardId] = title.GetString()!;
                    }
                }
            }
        }
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>Raised after <see cref="Cards"/>, <see cref="Summary"/> or <see cref="Message"/> changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The board that is read. Null when the model named none.</summary>
    public Guid? ProjectId { get; }

    /// <summary>True when a head supplied the client.</summary>
    public bool CanLoad => _client is not null && ProjectId is not null;

    /// <summary>The cards that have criteria, in the server's order. Empty before the first load.</summary>
    public IReadOnlyList<CriteriaCardRow> Cards { get; private set; } = [];

    /// <summary>One line over the whole board, such as "3 of 5 criteria met on 2 cards", or null before a load.</summary>
    public string? Summary { get; private set; }

    /// <summary>A refusal or failure in words, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Reads the board's criteria. A failure keeps what was shown and says why in <see cref="Message"/>.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_client is null)
        {
            Message = _notConnected;
        }
        else if (ProjectId is not { } project)
        {
            Message = "No board is selected.";
        }
        else
        {
            try
            {
                switch (await _client.ListAsync(project, ct).ConfigureAwait(true))
                {
                    case CriteriaListResult.Listed listed:
                        Cards = [.. listed.Cards.Where(c => c.Criteria.Count > 0).Select(Row)];
                        var met = Cards.Sum(c => c.Passed);
                        var total = Cards.Sum(c => c.Criteria.Count);
                        Summary = Cards.Count == 0
                            ? "No card has acceptance criteria."
                            : string.Create(CultureInfo.InvariantCulture, $"{met} of {total} criteria met on {Cards.Count} {(Cards.Count == 1 ? "card" : "cards")}");
                        Message = null;
                        break;
                    case CriteriaListResult.Invalid invalid:
                        Message = $"Criteria not loaded: {invalid.Reason}";
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Message = "Criteria could not be loaded. Try again.";
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private CriteriaCardRow Row(CardCriteria card)
    {
        var title = _titles.TryGetValue(card.CardId, out var known) ? known : $"Card {card.CardId.ToString("N")[..8]}";
        var rows = card.Criteria.Select(c => new CriterionRow(c.Text, c.Steps, c.Passes, c.Passes ? "Met" : "Not met", Describe(c))).ToList();
        return new CriteriaCardRow(card.CardId, title, rows.Count(r => r.Passes), rows);
    }

    private static string Describe(CriterionState c)
    {
        var expected = c.VerifiedBy == "reviewer" ? "a named reviewer" : "the server check";
        if (!c.Passes)
        {
            return $"Waiting for {expected}";
        }

        var when = c.PassedAt is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : "time unknown";
        return c.PassedBy == "system" && c.CheckRunId is { } run
            ? $"Passed by the server check {run.ToString("N")[..8]} at {when}"
            : $"Passed by a reviewer at {when}";
    }
}
