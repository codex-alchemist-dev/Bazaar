using Bazaar.Server.Souls;

namespace Bazaar.Server.Agents.Turns.Context;

/// <summary>Puts the agent's charter into the System section, when a charter source returns text.</summary>
public sealed class SoulContextSource(ISoulCharterSource charters) : IContextSource
{
    public int Order => ContextSourceOrder.Charter;

    private readonly ISoulCharterSource _charters = charters ?? throw new ArgumentNullException(nameof(charters));

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = await _charters.ReadCharterAsync(request.AgentId, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(text)
            ? []
            : [new ContextSourceItem(request.AgentId.ToString("D"), "charter", text, ContextSection.System)];
    }
}
