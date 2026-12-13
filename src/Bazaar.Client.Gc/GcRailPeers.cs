using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC list with what the rail needs beyond <c>gc.list</c> that the wire already carries: the other member of each direct message,
/// from <c>gc.members</c> (doc 02, GC members) and the caller's own principal id from <c>welcome</c> (doc 100 section 4, Rail: "DM: the
/// peer's avatar with its hue ring").
/// </summary>
/// <param name="Reply">The <c>gc.list</c> answer.</param>
/// <param name="Peers">The DM peer by GC id, for every DM whose other member is known.</param>
public sealed record GcRailFeed(GcListReply Reply, IReadOnlyDictionary<Guid, GcRailMember> Peers);

/// <summary>Finds the other member of each direct message in a GC list.</summary>
public static class GcRailPeers
{
    /// <summary>
    /// Asks <paramref name="members"/> for each DM's members and keeps the one that is not <paramref name="self"/>. A DM whose members
    /// cannot be read, or that does not have exactly one other member, gets no peer (the rail then shows a neutral face). With no
    /// <paramref name="self"/> nothing can be told apart, so no DM gets one.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, GcRailMember>> FindAsync(
        GcListReply reply,
        Guid? self,
        Func<Guid, CancellationToken, Task<GcMembersReply>> members,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(members);
        var peers = new Dictionary<Guid, GcRailMember>();
        if (self is not { } me) return peers;
        foreach (var item in reply.Items.Where(i => string.Equals(i.Kind, GcListItemViewModel.DirectMessageKind, StringComparison.Ordinal)))
        {
            GcMembersReply answer;
            try
            {
                answer = await members(item.GcId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is Abstractions.Wire.WireRequestException or InvalidOperationException or IOException)
            {
                continue;
            }

            var others = answer.Items.Where(m => m.PrincipalId != me).ToList();
            if (others.Count != 1) continue;
            var peer = others[0];
            string name = string.IsNullOrWhiteSpace(peer.Name) ? item.Title : peer.Name.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            peers[item.GcId] = new GcRailMember(peer.PrincipalId, name, string.Equals(peer.Kind, "agent", StringComparison.OrdinalIgnoreCase));
        }

        return peers;
    }
}
