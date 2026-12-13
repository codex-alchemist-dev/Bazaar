using System.ComponentModel;
using System.Globalization;
using Bazaar.Client.Org;

namespace Bazaar.Client.MemoryInbox;

/// <summary>An agent the filter and the erase form can name.</summary>
public sealed record InboxAgentChoice(string Id, string Name);

/// <summary>How an erase order picks its notes (docs/design/08-memory-system.md section 7.6: exactly one selector).</summary>
public enum EraseMode
{
    /// <summary>The notes named, one path per line.</summary>
    Paths,

    /// <summary>The agent's episodes older than a date.</summary>
    EpisodesBefore,

    /// <summary>Every note in the agent's private area.</summary>
    All,
}

/// <summary>One line of the diff between the current and the proposed note text.</summary>
public sealed record DiffLine(char Mark, string Text);

/// <summary>
/// The Memory inbox pane (docs/design/08-memory-system.md section 7.7, PROPOSED). Lists held candidates by status and agent, shows one as text
/// beside the current note with a line diff, and sends the owner's decisions one at a time: promote to T2 or T3, reject. The erase form builds one
/// order, shows what it will do and sends it only after a confirm button that stays off until the owner has typed the agent's name. Everything the
/// model wrote is shown as inert text under the server's untrusted label; nothing in it runs, links or reaches a model. The pane posts nothing to a GC
/// (the server does, section 7.4 item 4 and 7.6 item 4).
/// </summary>
public sealed class MemoryInboxViewModel : INotifyPropertyChanged
{
    /// <summary>What the pane says for a refusal because the session is not the owner's.</summary>
    public const string NotOwnerText = "Only the owner can manage memory.";

    /// <summary>What the pane says when the server maps no inbox routes.</summary>
    public const string NotServedText = "The server does not serve the memory inbox. Ask the operator to turn on the memory-inbox module.";

    /// <summary>The status filters in order. "all" sends no filter.</summary>
    public static IReadOnlyList<string> StatusFilters { get; } = ["pending", "promoted", "rejected", "stale", "all"];

    /// <summary>The page size asked of the server (it caps at 200).</summary>
    public const int PageSize = 100;

    private readonly IMemoryInboxPort _port;
    private readonly IOrgSnapshotSource? _org;
    private IReadOnlyList<InboxItemInfo> _items = [];
    private IReadOnlyList<InboxAgentChoice> _agents = [];
    private InboxItemInfo? _selected;
    private InboxItemDetail? _detail;
    private IReadOnlyList<DiffLine> _diff = [];
    private string _statusFilter = "pending";
    private string? _agentFilter;
    private string _listNotice = "";
    private string _detailNotice = "";
    private string _actionNotice = "";
    private string _rejectReason = "";
    private bool _busy;
    private bool _showErase;
    private string? _eraseAgentId;
    private EraseMode _eraseMode = EraseMode.Paths;
    private string _erasePaths = "";
    private string _eraseBefore = "";
    private bool _erasePreview;
    private string _eraseConfirm = "";
    private string _eraseNotice = "";

    /// <summary>Creates the view model. Without <paramref name="org"/> the agent filter and the erase form list no agents.</summary>
    public MemoryInboxViewModel(IMemoryInboxPort port, IOrgSnapshotSource? org = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _org = org;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The items of the current filter, newest first.</summary>
    public IReadOnlyList<InboxItemInfo> Items => _items;

    /// <summary>The agents from the org snapshot, by name.</summary>
    public IReadOnlyList<InboxAgentChoice> Agents => _agents;

    /// <summary>What the list says about its last load.</summary>
    public string ListNotice => _listNotice;

    /// <summary>The selected item, or null.</summary>
    public InboxItemInfo? Selected => _selected;

    /// <summary>The selected item's text, once fetched.</summary>
    public InboxItemDetail? Detail => _detail;

    /// <summary>The line diff from the current note to the proposed one. A create shows every line as added.</summary>
    public IReadOnlyList<DiffLine> Diff => _diff;

    /// <summary>What the detail says (loading, or why the text is not shown).</summary>
    public string DetailNotice => _detailNotice;

    /// <summary>What the last decision said.</summary>
    public string ActionNotice => _actionNotice;

    /// <summary>True while a request is in flight; every button is off.</summary>
    public bool Busy => _busy;

    /// <summary>The status filter: one of <see cref="StatusFilters"/>.</summary>
    public string StatusFilter => _statusFilter;

    /// <summary>The agent filter, or null for every agent.</summary>
    public string? AgentFilter => _agentFilter;

    /// <summary>The reason the next reject sends. Optional.</summary>
    public string RejectReason
    {
        get => _rejectReason;
        set => _rejectReason = value ?? "";
    }

    /// <summary>True when the right-hand side shows the erase form instead of an item.</summary>
    public bool ShowErase => _showErase;

    /// <summary>The agent the erase form names, or null.</summary>
    public string? EraseAgentId => _eraseAgentId;

    /// <summary>How the erase form picks its notes.</summary>
    public EraseMode EraseSelector => _eraseMode;

    /// <summary>The paths text of the erase form, one path per line.</summary>
    public string ErasePathsText
    {
        get => _erasePaths;
        set
        {
            _erasePaths = value ?? "";
            ResetPreview();
        }
    }

    /// <summary>The date text (yyyy-MM-dd) of the episodes-before selector.</summary>
    public string EraseBeforeText
    {
        get => _eraseBefore;
        set
        {
            _eraseBefore = value ?? "";
            ResetPreview();
        }
    }

    /// <summary>True once Erase was pressed and the preview is showing; nothing has been sent yet.</summary>
    public bool ErasePreviewing => _erasePreview;

    /// <summary>What the erase form says (a refusal, or how the last order ended).</summary>
    public string EraseNotice => _eraseNotice;

    /// <summary>The name the owner must type before Confirm turns on: the chosen agent's name.</summary>
    public string? EraseConfirmName => _agents.FirstOrDefault(a => string.Equals(a.Id, _eraseAgentId, StringComparison.OrdinalIgnoreCase))?.Name;

    /// <summary>What the owner has typed into the confirmation box.</summary>
    public string EraseConfirmText
    {
        get => _eraseConfirm;
        set
        {
            _eraseConfirm = value ?? "";

            // Typing must not rebuild the form (the box would lose focus); only the Confirm button listens to this name.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanConfirmErase)));
        }
    }

    /// <summary>True when the selected item is pending and no request is in flight.</summary>
    public bool CanDecide => !_busy && _selected is { IsPending: true } && _detail is not null;

    /// <summary>True when Confirm erase is on: previewing, the agent's name typed exactly, no request in flight.</summary>
    public bool CanConfirmErase =>
        !_busy && _erasePreview && EraseConfirmName is { Length: > 0 } name && string.Equals(_eraseConfirm.Trim(), name, StringComparison.Ordinal);

    /// <summary>The display name of an agent id, or its short id.</summary>
    public string AgentName(string agentId) =>
        _agents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.OrdinalIgnoreCase))?.Name ?? (agentId.Length > 8 ? agentId[..8] : agentId);

    /// <summary>Loads the agents and the items of the current filter. Keeps the selection when the item is still listed.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await LoadAgentsAsync(cancellationToken).ConfigureAwait(false);
        var list = await _port.ListAsync(_agentFilter, _statusFilter == "all" ? null : _statusFilter, PageSize, cancellationToken).ConfigureAwait(false);
        if (!list.IsOk)
        {
            _listNotice = Describe(list.Status, "The server could not list the memory inbox. Try again in a moment.");
            Raise();
            return;
        }

        _items = list.Value!;
        _listNotice = _items.Count == 0
            ? _statusFilter switch
            {
                "pending" => "Nothing is waiting for you. The dreaming pass proposes changes while an agent rests, when it is switched on.",
                "all" => "The inbox is empty.",
                _ => $"No {_statusFilter} items.",
            }
            : "";
        if (_selected is { } s)
        {
            var again = _items.FirstOrDefault(i => i.Id == s.Id);
            if (again is null)
            {
                _selected = null;
                _detail = null;
                _diff = [];
                _detailNotice = "";
            }
            else
            {
                _selected = again;
            }
        }

        Raise();
    }

    /// <summary>Changes the status filter and reloads.</summary>
    public async Task SetStatusFilterAsync(string status, CancellationToken cancellationToken = default)
    {
        var next = StatusFilters.Contains(status ?? "") ? status! : "pending";
        if (next == _statusFilter)
        {
            return;
        }

        _statusFilter = next;
        await LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the agent filter (null for every agent) and reloads.</summary>
    public async Task SetAgentFilterAsync(string? agentId, CancellationToken cancellationToken = default)
    {
        var next = string.IsNullOrEmpty(agentId) ? null : agentId;
        if (next == _agentFilter)
        {
            return;
        }

        _agentFilter = next;
        await LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Selects an item and fetches its text and the note as it is now.</summary>
    public async Task SelectAsync(InboxItemInfo item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        _showErase = false;
        _selected = item;
        _detail = null;
        _diff = [];
        _detailNotice = "Loading the proposed text.";
        _actionNotice = "";
        _rejectReason = "";
        Raise();
        var result = await _port.GetAsync(item.Id, cancellationToken).ConfigureAwait(false);
        if (!result.IsOk)
        {
            _detailNotice = result.Status == InboxCallStatus.NotFound
                ? "That item no longer exists."
                : Describe(result.Status, "The server could not send the item. Try again in a moment.");
            Raise();
            return;
        }

        _detail = result.Value;
        _diff = Diff_(result.Value!.CurrentText, result.Value.ProposedText);
        _detailNotice = "";
        Raise();
    }

    /// <summary>Promotes the selected pending item at <paramref name="tier"/> (<c>T2</c> or <c>T3</c>).</summary>
    public async Task PromoteAsync(string tier, CancellationToken cancellationToken = default)
    {
        if (!CanDecide || tier is not ("T2" or "T3"))
        {
            return;
        }

        var item = _selected!;
        await RunAsync(async ct =>
        {
            var status = await _port.PromoteAsync(item.Id, tier, ct).ConfigureAwait(false);
            _actionNotice = status switch
            {
                InboxCallStatus.Ok => $"\"{item.Title}\" is written to {item.Path} at {tier}. The agent's home chat says so.",
                InboxCallStatus.Stale => "The note this was based on changed since it was proposed, so nothing was written. The item is now stale.",
                InboxCallStatus.NotPending => "Someone already decided this item. The list is reloaded.",
                InboxCallStatus.NotFound => "That item no longer exists.",
                InboxCallStatus.CommitFailed => "The Vault commit failed. Nothing was written, and the item is still pending.",
                _ => Describe(status, "The server could not take the request. Nothing was changed."),
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rejects the selected pending item with the typed reason. Nothing is written.</summary>
    public async Task RejectAsync(CancellationToken cancellationToken = default)
    {
        if (!CanDecide)
        {
            return;
        }

        var item = _selected!;
        var reason = _rejectReason;
        await RunAsync(async ct =>
        {
            var status = await _port.RejectAsync(item.Id, reason, ct).ConfigureAwait(false);
            _actionNotice = status switch
            {
                InboxCallStatus.Ok => $"\"{item.Title}\" is rejected. Nothing was written.",
                InboxCallStatus.NotPending => "Someone already decided this item. The list is reloaded.",
                InboxCallStatus.NotFound => "That item no longer exists.",
                _ => Describe(status, "The server could not take the request. Nothing was changed."),
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens the erase form on the right and clears its last answer.</summary>
    public void OpenErase()
    {
        _showErase = true;
        _selected = null;
        _detail = null;
        _diff = [];
        _eraseNotice = "";
        ResetPreview();
        Raise();
    }

    /// <summary>Closes the erase form.</summary>
    public void CloseErase()
    {
        _showErase = false;
        ResetPreview();
        Raise();
    }

    /// <summary>Names the agent of the erase form. Changing it ends any preview.</summary>
    public void SetEraseAgent(string? agentId)
    {
        _eraseAgentId = string.IsNullOrEmpty(agentId) ? null : agentId;
        ResetPreview();
        Raise();
    }

    /// <summary>Chooses the erase selector. Changing it ends any preview.</summary>
    public void SetEraseMode(EraseMode mode)
    {
        _eraseMode = mode;
        ResetPreview();
        Raise();
    }

    /// <summary>Checks the form and shows what the order will do. Sends nothing.</summary>
    public void PreviewErase()
    {
        if (_busy)
        {
            return;
        }

        _eraseConfirm = "";
        _erasePreview = false;
        if (!TryBuildOrder(out _, out var problem))
        {
            _eraseNotice = problem;
            Raise();
            return;
        }

        _eraseNotice = "";
        _erasePreview = true;
        Raise();
    }

    /// <summary>What the erase will do, in words, for the preview.</summary>
    public string ErasePreviewText()
    {
        if (!TryBuildOrder(out var order, out _))
        {
            return "";
        }

        var who = EraseConfirmName ?? order!.AgentId;
        var what = order!.All
            ? $"every note in {who}'s private memory"
            : order.EpisodesBefore is { } before
                ? $"{who}'s episodes older than {before:yyyy-MM-dd}"
                : $"{order.Paths!.Count} note(s) of {who}";
        return $"This will erase {what}. Each selected note becomes a tombstone, the held inbox items for them are deleted, and the earlier text stays in the Vault's git history until the history question in the memory design (section 9) is answered. It cannot be undone from here.";
    }

    /// <summary>Sends the order. Only works while previewing with the agent's name typed exactly.</summary>
    public async Task ConfirmEraseAsync(CancellationToken cancellationToken = default)
    {
        if (!CanConfirmErase || !TryBuildOrder(out var order, out _))
        {
            return;
        }

        _busy = true;
        Raise();
        EraseOutcome outcome;
        try
        {
            outcome = await _port.EraseAsync(order!, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
        }

        _erasePreview = false;
        _eraseConfirm = "";
        _eraseNotice = outcome.Status switch
        {
            InboxCallStatus.Ok => $"Erased {outcome.Notes} note(s) and removed {outcome.InboxItems} held item(s)" + (outcome.Skipped > 0 ? $"; {outcome.Skipped} could not be erased" : "")
                + (outcome.CommitSha is { Length: >= 8 } sha ? $". Vault commit {sha[..8]}." : ".") + " The earlier text is still in the Vault's git history. The agent's home chat says so.",
            InboxCallStatus.Held => "A legal hold covers memory, so nothing was erased." + Tail(outcome.Detail),
            InboxCallStatus.TooMany => "That selects more notes than one order may erase, so nothing was erased. Narrow it or repeat it." + Tail(outcome.Detail),
            InboxCallStatus.BadRequest => "The server refused the order as malformed or outside the agent's own memory. Nothing was erased." + Tail(outcome.Detail),
            InboxCallStatus.CommitFailed => "The Vault commit failed. Nothing was erased.",
            _ => Describe(outcome.Status, "The server could not take the order. Nothing was erased."),
        };
        await LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds the line diff from <paramref name="current"/> to <paramref name="proposed"/>.</summary>
    internal static IReadOnlyList<DiffLine> Diff_(string? current, string proposed)
    {
        var a = current is null ? [] : Lines(current);
        var b = Lines(proposed);
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var lines = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y])
            {
                lines.Add(new(' ', a[x]));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
            {
                lines.Add(new('-', a[x++]));
            }
            else
            {
                lines.Add(new('+', b[y++]));
            }
        }

        while (x < a.Length)
        {
            lines.Add(new('-', a[x++]));
        }

        while (y < b.Length)
        {
            lines.Add(new('+', b[y++]));
        }

        return lines;
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static string Tail(string? detail) => string.IsNullOrWhiteSpace(detail) ? "" : " " + detail.Trim();

    private bool TryBuildOrder(out EraseOrderInput? order, out string problem)
    {
        order = null;
        problem = "";
        if (_eraseAgentId is null)
        {
            problem = "Pick the agent whose memory to erase.";
            return false;
        }

        switch (_eraseMode)
        {
            case EraseMode.All:
                order = new EraseOrderInput(_eraseAgentId, null, null, true);
                return true;
            case EraseMode.EpisodesBefore:
                if (!DateOnly.TryParseExact(_eraseBefore.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    problem = "Type the date as yyyy-MM-dd.";
                    return false;
                }

                order = new EraseOrderInput(_eraseAgentId, null, date, false);
                return true;
            default:
                var paths = _erasePaths.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (paths.Length == 0)
                {
                    problem = "Type at least one note path, one per line.";
                    return false;
                }

                order = new EraseOrderInput(_eraseAgentId, paths, null, false);
                return true;
        }
    }

    private void ResetPreview()
    {
        _erasePreview = false;
        _eraseConfirm = "";
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        Raise();
        try
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
        }

        // The list and the open item reload after a decision, so the status the server holds is the one shown.
        var keep = _selected;
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (keep is not null && _selected is null)
        {
            // Filtered out of the list (pending items become decided): keep the item open with its new state from the server.
            var shown = await _port.GetAsync(keep.Id, cancellationToken).ConfigureAwait(false);
            if (shown.IsOk)
            {
                _selected = shown.Value!.Item;
                _detail = shown.Value;
                _diff = Diff_(shown.Value.CurrentText, shown.Value.ProposedText);
                Raise();
            }
        }
    }

    private async Task LoadAgentsAsync(CancellationToken cancellationToken)
    {
        if (_org is null || _agents.Count > 0)
        {
            return;
        }

        try
        {
            var snapshot = await _org.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _agents = [.. snapshot.Agents.Select(a => new InboxAgentChoice(a.Id, a.Name)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
#pragma warning disable CA1031 // A failed read means no agent list; the inbox still shows.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _agents = [];
        }
    }

    private static string Describe(InboxCallStatus status, string otherwise) => status switch
    {
        InboxCallStatus.NotOwner => NotOwnerText,
        InboxCallStatus.NotServed => NotServedText,
        InboxCallStatus.Unavailable => "The server has no memory inbox store right now, or could not be reached. Nothing was changed.",
        InboxCallStatus.BadRequest => "The server refused the request as malformed. Nothing was changed.",
        _ => otherwise,
    };

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
