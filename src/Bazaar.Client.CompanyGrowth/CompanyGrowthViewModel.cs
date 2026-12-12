using System.ComponentModel;
using System.Runtime.CompilerServices;
using Bazaar.Client.Approvals;
using Bazaar.Client.Org;
using Bazaar.Client.TalentPool;

namespace Bazaar.Client.CompanyGrowth;

/// <summary>An agent the open-chat form can add.</summary>
/// <param name="Id">The agent id.</param>
/// <param name="Name">The name to show.</param>
public sealed record AgentChoice(string Id, string Name);

/// <summary>
/// The two forms of the Company growth pane (doc 45 section 1.15b, Client screens, PROPOSED): hire an agent and open a chat. It holds
/// what the owner typed, sends one request at a time, and shows the server's plain answer. A hire whose tools lack the owner's signed
/// grant (202) shows the grant card; Approve goes through the same <see cref="ToolGrantGate"/> as the Talent Pool pane, and a sent grant
/// repeats the same hire on its own. Nothing here is signed or approved by anything but that button. Dictation fills no field.
/// </summary>
public sealed class CompanyGrowthViewModel : INotifyPropertyChanged
{
    /// <summary>What the pane says when a hire needs a grant and this device has no way to sign one.</summary>
    public const string NoSigningDeviceText = "These tools need your signed approval, and this device cannot sign. Approve them on a device with a fingerprint or face check, then press Hire again.";

    /// <summary>What the pane says when the server serves no tool-grant routes (the optional <c>talent-pool-http</c> component is off).</summary>
    public const string NoGrantRoutesText = "The server does not serve tool grants. Ask the operator to turn on the talent-pool-http module, then press Hire again.";

    /// <summary>What the pane says for a refusal because the session is not the owner's.</summary>
    public const string NotOwnerText = "Only the owner can add agents or chats.";

    private readonly ICompanyGrowthPort _port;
    private readonly IPendingToolGrantSource? _grants;
    private readonly ToolGrantGate? _gate;
    private readonly IOrgSnapshotSource? _org;
    private readonly List<AgentChoice> _hired = [];
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AgentChoice> _choices = [];
    private ToolGrantCard? _grantCard;
    private bool _addBusy;
    private bool _chatBusy;
    private string _name = "";
    private string _prompt = "";
    private string _role = "";
    private string _toolsText = "";
    private string _modelsText = "";
    private string _addNotice = "";
    private string _grantNotice = "";
    private string _chatTitle = "";
    private bool _chatDirect;
    private string _agentIdsText = "";
    private string _chatNotice = "";
    private string? _openedChatId;
    private string? _lastHiredId;

    /// <summary>Creates the view model. Without a <paramref name="gate"/> or <paramref name="grants"/> a hire with tools stops at the plain notice.</summary>
    public CompanyGrowthViewModel(ICompanyGrowthPort port, IPendingToolGrantSource? grants = null, ToolGrantGate? gate = null, IOrgSnapshotSource? org = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _grants = grants;
        _gate = gate;
        _org = org;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The agent's name.</summary>
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>The Soul prompt.</summary>
    public string Prompt { get => _prompt; set => Set(ref _prompt, value); }

    /// <summary>Optional role name.</summary>
    public string Role { get => _role; set => Set(ref _role, value); }

    /// <summary>Tools, one per line or comma separated. Blank asks for none.</summary>
    public string ToolsText { get => _toolsText; set => Set(ref _toolsText, value); }

    /// <summary>Provider-qualified models, one per line or comma separated. Blank takes the server's default route.</summary>
    public string ModelsText { get => _modelsText; set => Set(ref _modelsText, value); }

    /// <summary>What the add-agent form says about its last request.</summary>
    public string AddNotice => _addNotice;

    /// <summary>True while a hire request is in flight; the button is off.</summary>
    public bool AddBusy => _addBusy;

    /// <summary>The grant card waiting for the owner, or null.</summary>
    public ToolGrantCard? GrantCard => _grantCard;

    /// <summary>What the grant section says after Approve.</summary>
    public string GrantNotice => _grantNotice;

    /// <summary>True when this device can sign a grant, so the card shows an Approve button.</summary>
    public bool CanSignGrant => _gate is not null;

    /// <summary>The id of the agent hired last, or null.</summary>
    public string? LastHiredId => _lastHiredId;

    /// <summary>The chat title.</summary>
    public string ChatTitle { get => _chatTitle; set => Set(ref _chatTitle, value); }

    /// <summary>True for a direct chat with exactly one agent.</summary>
    public bool ChatDirect { get => _chatDirect; set => Set(ref _chatDirect, value); }

    /// <summary>Agent ids typed by hand, one per line or comma separated. Used with the picked agents.</summary>
    public string AgentIdsText { get => _agentIdsText; set => Set(ref _agentIdsText, value); }

    /// <summary>The agents the form offers: the org snapshot plus every agent hired here.</summary>
    public IReadOnlyList<AgentChoice> Choices => _choices;

    /// <summary>What the open-chat form says about its last request.</summary>
    public string ChatNotice => _chatNotice;

    /// <summary>True while a chat request is in flight.</summary>
    public bool ChatBusy => _chatBusy;

    /// <summary>The id of the chat the last request opened, or null.</summary>
    public string? OpenedChatId => _openedChatId;

    /// <summary>True when <paramref name="agentId"/> is picked for the chat.</summary>
    public bool IsSelected(string agentId) => _selected.Contains(agentId);

    /// <summary>Picks or drops an agent for the chat.</summary>
    public void SetSelected(string agentId, bool selected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        if (selected ? _selected.Add(agentId) : _selected.Remove(agentId))
        {
            Raise();
        }
    }

    /// <summary>Reads the org snapshot, if the head supplied a source, and merges it with the agents hired here. A failed read keeps what is shown.</summary>
    public async Task LoadAgentsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<OrgAgentSummary> known = [];
        if (_org is not null)
        {
            try
            {
                known = (await _org.GetSnapshotAsync(cancellationToken).ConfigureAwait(false)).Agents;
            }
#pragma warning disable CA1031 // Any read failure means no list; the owner can still type ids.
            catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
            {
                known = [];
            }
        }

        var merged = new Dictionary<string, AgentChoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in known)
        {
            merged[agent.Id] = new AgentChoice(agent.Id, agent.Name);
        }

        foreach (var agent in _hired)
        {
            merged[agent.Id] = agent;
        }

        _choices = [.. merged.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
        Raise();
    }

    /// <summary>Sends the hire request. A second press while one is in flight does nothing.</summary>
    public async Task HireAsync(CancellationToken cancellationToken = default)
    {
        if (_addBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_name) || string.IsNullOrWhiteSpace(_prompt))
        {
            _addNotice = "Give the agent a name and a prompt.";
            Raise();
            return;
        }

        _addBusy = true;
        _addNotice = "";
        Raise();
        try
        {
            var input = new AddAgentInput(_name.Trim(), _prompt, string.IsNullOrWhiteSpace(_role) ? null : _role.Trim(), Lines(_toolsText), Lines(_modelsText));
            var outcome = await _port.AddAgentAsync(input, cancellationToken).ConfigureAwait(false);
            switch (outcome.Status)
            {
                case AddAgentStatus.Hired:
                    _grantCard = null;
                    _grantNotice = "";
                    _lastHiredId = outcome.AgentId;
                    if (outcome.AgentId is not null)
                    {
                        _hired.RemoveAll(a => string.Equals(a.Id, outcome.AgentId, StringComparison.OrdinalIgnoreCase));
                        _hired.Add(new AgentChoice(outcome.AgentId, input.Name));
                    }

                    _addNotice = $"{input.Name} is hired. It introduces itself in its home chat before it takes work.";

                    // The fields are cleared so a second press cannot hire the same agent twice. Models stay: the next hire usually takes the same ones.
                    Name = "";
                    Prompt = "";
                    Role = "";
                    ToolsText = "";
                    break;
                case AddAgentStatus.AwaitingToolGrant:
                    await ShowGrantCardAsync(outcome, cancellationToken).ConfigureAwait(false);
                    break;
                case AddAgentStatus.Invalid:
                    _addNotice = "The server refused that agent. Check the name, the prompt and the tool names.";
                    break;
                case AddAgentStatus.NotOwner:
                    _addNotice = NotOwnerText;
                    break;
                case AddAgentStatus.Refused:
                    _addNotice = "The server refused the hire. A model may be off the whitelist, or no default model route exists yet.";
                    break;
                default:
                    _addNotice = "The server could not take the request. Nothing was changed. Try again in a moment.";
                    break;
            }
        }
        finally
        {
            _addBusy = false;
            Raise();
        }

        if (_hired.Count > 0)
        {
            await LoadAgentsAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Approves the shown grant through the gate (fresh biometric, device signature). A sent grant repeats the hire.</summary>
    public async Task ApproveGrantAsync(CancellationToken cancellationToken = default)
    {
        if (_gate is null || _grantCard is not { } card || _addBusy)
        {
            return;
        }

        _addBusy = true;
        Raise();
        ToolGrantResult result;
        try
        {
            result = await _gate.ApproveAsync(card, ApprovalInputSource.CardButton, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _addBusy = false;
        }

        if (result.IsSent)
        {
            _grantNotice = "Tool grant approved. Hiring now.";
            Raise();
            await HireAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        _grantNotice = result.Refusal switch
        {
            ToolGrantRefusal.BiometricCancelled => "Cancelled. Nothing was sent.",
            ToolGrantRefusal.BiometricFailed => "Fingerprint or face check failed. Nothing was sent.",
            ToolGrantRefusal.SigningFailed => "The approval key could not sign. Nothing was sent.",
            ToolGrantRefusal.AlreadyDecided => "This grant was already signed on this device. Press Hire again.",
            ToolGrantRefusal.SendFailed => "The grant was signed but could not be sent. It will not be resent; check the template.",
            _ => "This grant was refused. Nothing was sent.",
        };
        Raise();
    }

    /// <summary>Sends the open-chat request. A second press while one is in flight does nothing.</summary>
    public async Task OpenChatAsync(CancellationToken cancellationToken = default)
    {
        if (_chatBusy)
        {
            return;
        }

        var ids = _selected.Concat(Lines(_agentIdsText)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!_chatDirect && string.IsNullOrWhiteSpace(_chatTitle))
        {
            _chatNotice = "Give the chat a title.";
            Raise();
            return;
        }

        if (_chatDirect && ids.Count != 1)
        {
            _chatNotice = "A direct chat needs exactly one agent.";
            Raise();
            return;
        }

        _chatBusy = true;
        _chatNotice = "";
        Raise();
        try
        {
            var outcome = await _port.OpenChatAsync(new OpenChatInput(_chatTitle.Trim(), _chatDirect, ids), cancellationToken).ConfigureAwait(false);
            if (outcome.Status == OpenChatStatus.Opened)
            {
                _openedChatId = outcome.GcId;
                _chatNotice = $"Chat opened with {outcome.Added?.Count ?? 0} agent(s).";
                ChatTitle = "";
                AgentIdsText = "";
                _selected.Clear();
            }
            else
            {
                _chatNotice = outcome.Status switch
                {
                    OpenChatStatus.Invalid => "The server refused that chat. Check the title and the agent ids.",
                    OpenChatStatus.NotOwner => NotOwnerText,
                    OpenChatStatus.AgentNotFound => "One of those agents does not exist.",
                    _ => "The server could not take the request. Nothing was changed. Try again in a moment.",
                };
            }
        }
        finally
        {
            _chatBusy = false;
            Raise();
        }
    }

    private async Task ShowGrantCardAsync(AddAgentOutcome outcome, CancellationToken cancellationToken)
    {
        _grantCard = null;
        if (_gate is null || _grants is null)
        {
            _addNotice = NoSigningDeviceText;
            return;
        }

        IReadOnlyList<ToolGrantCard> pending;
        try
        {
            pending = await _grants.ListPendingAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failed list means no card; the owner can press Hire again.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _addNotice = exception is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? NoGrantRoutesText
                : "The server could not list the tool grant. Nothing was approved. Press Hire again.";
            return;
        }

        _grantCard = pending.FirstOrDefault(c => c.TemplateId == outcome.TemplateId && c.Version == outcome.Version);
        _grantNotice = "";
        _addNotice = _grantCard is null
            ? "The server did not list the tool grant yet. Press Hire again in a moment."
            : "This agent asks for tools. Nothing is hired until you approve them.";
    }

    private static List<string> Lines(string text) =>
        [.. text.Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    private void Set(ref string field, string? value, [CallerMemberName] string? name = null)
    {
        var next = value ?? "";
        if (field == next)
        {
            return;
        }

        field = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
