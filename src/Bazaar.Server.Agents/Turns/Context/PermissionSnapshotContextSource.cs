using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Agents.Turns.Context;

/// <summary>
/// Appends the agent's permission snapshot after the history (doc 17, "Permission snapshot"). It emits one short item, and only
/// when the snapshot changed since this agent's last turn, so the prompt stays cache-friendly. The item is information for the
/// model and grants nothing: the dispatcher still decides from the real policy state.
/// </summary>
/// <remarks>
/// The "last shown" memory is in process. After a restart the first turn shows the snapshot again, which is harmless.
/// A failed read throws, so the turn fails closed rather than showing a stale permission level.
/// </remarks>
public sealed class PermissionSnapshotContextSource(IPermissionSnapshotSource? source) : IContextSource
{
    private readonly IPermissionSnapshotSource? _source = source;
    private readonly ConcurrentDictionary<Guid, string> _lastShown = new();

    /// <inheritdoc />
    public int Order => ContextSourceOrder.PermissionSnapshot;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_source is null)
        {
            return [];
        }

        var snapshot = await _source.ReadAsync(request.AgentId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return [];
        }

        var text = Render(snapshot);
        if (_lastShown.TryGetValue(request.AgentId, out var previous) && previous == text)
        {
            return [];
        }

        _lastShown[request.AgentId] = text;
        return [new ContextSourceItem(request.AgentId.ToString("D"), VersionOf(text), text, ContextSection.PermissionSnapshot)];
    }

    /// <summary>The snapshot text. It names only the taint level; it carries no policy text and no taint source.</summary>
    public static string Render(PermissionSnapshot snapshot)
    {
        var withheld = snapshot.Withheld.Count == 0 ? "none" : string.Join(", ", snapshot.Withheld.Order(StringComparer.Ordinal));
        var granted = snapshot.Granted.Count == 0
            ? "none"
            : string.Join(", ", snapshot.Granted.Select(g => $"{g.Tool} until {g.ExpiresAt:O}"));
        return "Permission snapshot (server-authored; information only, it grants nothing): "
            + $"taint {snapshot.Taint.ToString().ToLowerInvariant()}. "
            + $"Withheld tools: {withheld}. Approved and not yet used: {granted}.";
    }

    private static string VersionOf(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
