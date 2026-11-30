using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Souls;

/// <summary>
/// The Souls pane's view model (<see cref="PaneKinds.Souls"/>). The pane shows one agent's profile card, read from the profile route.
/// The agent is named by the descriptor model's <c>agentId</c>. Without a client the pane says it is not connected; without an agent
/// id it asks the person to choose one. A missing profile and an unreachable server each have their own sentence.
/// </summary>
public sealed class SoulsPaneViewModel : IPaneViewModel, INotifyPropertyChanged
{
    /// <summary>What the pane says when the head supplies no profile client.</summary>
    public const string NotConnectedText = "Not connected. Soul profiles load from the server, and none is connected here.";

    /// <summary>What the pane says when the descriptor names no agent.</summary>
    public const string NoAgentText = "Choose an agent to see its Soul profile.";

    /// <summary>What the pane says when the server has no profile to show for the agent.</summary>
    public const string NoProfileText = "This agent has no profile to show.";

    /// <summary>What the pane says when the server cannot be reached to show the profile.</summary>
    public const string LoadFailedText = "The server could not show this profile.";

    private readonly HttpSoulProfileClient? _client;
    private SoulProfileViewModel? _profile;
    private string _notice;

    public SoulsPaneViewModel(PaneDescriptor descriptor, HttpSoulProfileClient? client)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        Kind = descriptor.Kind;
        Title = descriptor.Title;
        AgentId = ReadAgentId(descriptor.Model);
        _client = client;
        _notice = client is null ? NotConnectedText : AgentId is null ? NoAgentText : "";
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    public string Title { get; }

    /// <summary>The agent the pane shows, or null when the descriptor names none.</summary>
    public Guid? AgentId { get; }

    /// <summary>The profile card, after <see cref="LoadAsync"/> found a profile.</summary>
    public SoulProfileViewModel? Profile => _profile;

    /// <summary>What the pane says about its state, or empty when the card is shown.</summary>
    public string Notice => _notice;

    /// <summary>Reads the agent's profile. Does nothing when there is no client or no agent.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null || AgentId is not { } agentId)
        {
            return;
        }

        try
        {
            var agent = await _client.GetAsync(agentId, cancellationToken);
            _profile = agent is null ? null : new SoulProfileViewModel(agent.Profile, agent.Versions);
            _notice = agent is null ? NoProfileText : "";
        }
        catch (HttpRequestException)
        {
            _profile = null;
            _notice = LoadFailedText;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>Reads <c>agentId</c> from the model when it is a GUID string; anything else names no agent.</summary>
    private static Guid? ReadAgentId(JsonElement model) =>
        model.ValueKind == JsonValueKind.Object
        && model.TryGetProperty("agentId", out var id)
        && id.ValueKind == JsonValueKind.String
        && Guid.TryParse(id.GetString(), out var agentId)
            ? agentId
            : null;
}
