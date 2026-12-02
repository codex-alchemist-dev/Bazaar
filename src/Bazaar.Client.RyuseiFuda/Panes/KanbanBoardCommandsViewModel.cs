using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>One card the blocker and blocked pickers can choose.</summary>
public sealed record KanbanPickerCard(Guid Id, string Title);

/// <summary>
/// The owner's board commands pane (pane kind <see cref="PaneKinds.RyuseiBoardCommands"/>, doc 12 "Owner board commands" and
/// "Client board commands" [PROPOSED]). Model: the board snapshot the Kanban pane reads, <c>{ "projectId", "cards": [ { "id",
/// "title" } ] }</c>; both fields are optional and a bad card is left out, so an empty model gives an empty picker.
/// </summary>
/// <remarks>
/// Each command goes to <see cref="IKanbanBoardCommandClient"/> and the pane shows the server's answer in
/// <see cref="Message"/>. It never changes <see cref="Cards"/> or the board on its own: the cards come from the next board
/// snapshot, and <see cref="Applied"/> tells the head to fetch it. Without a client the commands report that they are not
/// connected.
/// </remarks>
public sealed class KanbanBoardCommandsViewModel : IPaneViewModel
{
    private const string _notConnected = "Board commands are not connected to a server.";
    private const string _notSent = "The command was not sent. Try again.";

    private readonly IKanbanBoardCommandClient? _client;

    /// <param name="descriptor">The pane descriptor, with the current board snapshot as its model.</param>
    /// <param name="client">The wire client, or null when the head has none (the commands then report not connected).</param>
    public KanbanBoardCommandsViewModel(PaneDescriptor descriptor, IKanbanBoardCommandClient? client = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = descriptor.Title;
        _client = client;

        var cards = new List<KanbanPickerCard>();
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
                        cards.Add(new KanbanPickerCard(cardId, title.GetString()!));
                    }
                }
            }
        }

        Cards = cards;
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>Raised after the server applied a command, so the head can fetch the new board snapshot.</summary>
    public event EventHandler? Applied;

    /// <summary>The cards of the current board, for the blocker and blocked pickers.</summary>
    public IReadOnlyList<KanbanPickerCard> Cards { get; }

    /// <summary>True when a head supplied the client, so the commands can run.</summary>
    public bool CanCommand => _client is not null;

    /// <summary>The board name typed for create or rename.</summary>
    public string BoardName { get; set; } = string.Empty;

    /// <summary>The selected board. Null until one is picked or created; create with a value renames that board.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>Title of the card to pin.</summary>
    public string PinTitle { get; set; } = string.Empty;

    /// <summary>The GC the pinned message is in, as typed (a GUID).</summary>
    public string PinGcId { get; set; } = string.Empty;

    /// <summary>The pinned message's id, as typed (a GUID).</summary>
    public string PinMessageId { get; set; } = string.Empty;

    /// <summary>The picked blocker card (the one that must finish first).</summary>
    public Guid? BlockerId { get; set; }

    /// <summary>The picked blocked card (the one that waits).</summary>
    public Guid? BlockedId { get; set; }

    /// <summary>What the last command came to, in words, or null before any command.</summary>
    public string? Message { get; private set; }

    /// <summary>True when <see cref="Message"/> reports a refusal or a failure; false when the server applied the command.</summary>
    public bool IsError { get; private set; }

    /// <summary>Creates the named board, or renames the selected one. On success the board is selected and the name field cleared.</summary>
    public async Task CreateBoardAsync(CancellationToken ct = default)
    {
        if (_client is null)
        {
            Fail(_notConnected);
            return;
        }

        var result = await RunAsync(() => _client.CreateBoardAsync(BoardName, ProjectId, ct), ct).ConfigureAwait(true);
        switch (result)
        {
            case CreateBoardResult.Applied applied:
                ProjectId = applied.ProjectId;
                BoardName = string.Empty;
                Succeed($"Board saved ({applied.ProjectId:D}).");
                break;
            case CreateBoardResult.Invalid invalid:
                Fail($"Board not saved: {invalid.Reason}");
                break;
        }
    }

    /// <summary>Pins the typed GC message as a Backlog card on the selected board.</summary>
    public async Task PinCardAsync(CancellationToken ct = default)
    {
        if (_client is null)
        {
            Fail(_notConnected);
            return;
        }

        if (ProjectId is not { } project)
        {
            Fail("Select or create a board first.");
            return;
        }

        if (!Guid.TryParse(PinGcId, CultureInfo.InvariantCulture, out var gcId) ||
            !Guid.TryParse(PinMessageId, CultureInfo.InvariantCulture, out var messageId))
        {
            Fail("The GC id and the message id must be ids.");
            return;
        }

        var result = await RunAsync(() => _client.PinCardAsync(project, gcId, messageId, PinTitle, ct), ct).ConfigureAwait(true);
        switch (result)
        {
            case PinCardResult.Created created:
                PinTitle = string.Empty;
                PinMessageId = string.Empty;
                Succeed($"Card pinned ({created.TaskId:D}).");
                break;
            case PinCardResult.Refused refused:
                Fail($"Pin refused: {refused.Reason}");
                break;
            case PinCardResult.Invalid invalid:
                Fail($"Pin not accepted: {invalid.Reason}");
                break;
        }
    }

    /// <summary>Adds the edge "blocker blocks blocked" for the picked cards.</summary>
    public Task AddEdgeAsync(CancellationToken ct = default) => EdgeAsync(remove: false, ct);

    /// <summary>Removes the edge "blocker blocks blocked" for the picked cards.</summary>
    public Task RemoveEdgeAsync(CancellationToken ct = default) => EdgeAsync(remove: true, ct);

    private async Task EdgeAsync(bool remove, CancellationToken ct)
    {
        if (_client is null)
        {
            Fail(_notConnected);
            return;
        }

        if (ProjectId is not { } project)
        {
            Fail("Select or create a board first.");
            return;
        }

        if (BlockerId is not { } blocker || BlockedId is not { } blocked)
        {
            Fail("Pick a blocker card and a blocked card.");
            return;
        }

        var result = await RunAsync(
            () => remove ? _client.RemoveEdgeAsync(project, blocker, blocked, ct) : _client.AddEdgeAsync(project, blocker, blocked, ct),
            ct).ConfigureAwait(true);

        switch (result)
        {
            case EdgeResult.Added:
                Succeed("Edge added.");
                break;
            case EdgeResult.Removed:
                Succeed("Edge removed.");
                break;
            case EdgeResult.NotPresent:
                Fail("Nothing to remove: that edge does not exist.");
                break;
            case EdgeResult.NotFound:
                Fail("Edge refused: one of the cards no longer exists.");
                break;
            case EdgeResult.CrossProject:
                Fail("Edge refused: the cards are on different boards.");
                break;
            case EdgeResult.SelfEdge:
                Fail("Edge refused: a card cannot block itself.");
                break;
            case EdgeResult.Duplicate:
                Fail("Edge refused: that edge already exists.");
                break;
            case EdgeResult.Cycle cycle:
                Fail(cycle.Path.Count == 0
                    ? "Edge refused: it would close a dependency cycle."
                    : "Edge refused: it would close a dependency cycle: " + string.Join(" → ", cycle.Path.Select(TitleOf)) + ".");
                break;
            case EdgeResult.TooManyBlockers:
                Fail("Edge refused: that card already has the most blockers allowed.");
                break;
            case EdgeResult.Invalid invalid:
                Fail($"Edge not accepted: {invalid.Reason}");
                break;
        }
    }

    private string TitleOf(Guid id) => Cards.FirstOrDefault(card => card.Id == id)?.Title ?? id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Runs one client call. A cancelled call is rethrown; any other failure leaves a message and returns null.</summary>
    private async Task<T?> RunAsync<T>(Func<Task<T>> call, CancellationToken ct)
        where T : class
    {
        try
        {
            return await call().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The reason is not shown: it can carry server text, and nothing here changes until the server confirms.
            Fail(_notSent);
            return null;
        }
    }

    private void Succeed(string message)
    {
        Message = message;
        IsError = false;
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void Fail(string message)
    {
        Message = message;
        IsError = true;
    }
}
