using System.Text.RegularExpressions;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support;

/// <summary>
/// Resolves <c>TKT-</c> ids in a free-text reason (doc 72's access grants, doc 77 section 9.4). A link is a resolution, never a
/// requirement: an id the viewer may see resolves to its ticket, any other id resolves to nothing, and nothing is ever refused. The
/// resolved and unresolvable counters exist because this link would otherwise break silently.
/// </summary>
public sealed partial class SupportReasonLinks(
    ITicketStore store,
    TicketService tickets,
    ISupportCapabilityChecker caps,
    SupportAudit audit,
    SupportCounters counters) : ISupportReasonLinks
{
    public const int MaxScannedChars = 10_000;
    public const int MaxRefs = 20;

    private readonly SupportAccess _access = new(caps);

    public async ValueTask<IReadOnlyList<ReasonTicketRef>> ResolveReasonAsync(string freeText, Principal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(freeText);
        ArgumentNullException.ThrowIfNull(viewer);
        var text = freeText.Length > MaxScannedChars ? freeText[..MaxScannedChars] : freeText;
        var ids = Extract(text).Take(MaxRefs).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var role = await _access.RoleOfAsync(viewer, ct).ConfigureAwait(false);
        var canSee = viewer.Kind is PrincipalKind.User or PrincipalKind.Agent;
        var resolved = new List<ReasonTicketRef>();
        foreach (var id in ids)
        {
            var ticket = canSee ? await store.GetAsync(id, ct).ConfigureAwait(false) : null;
            if (ticket is not null && (role.CanViewAll || ticket.CreatedBy.Equals(viewer)))
            {
                resolved.Add(new ReasonTicketRef(ticket.Id, ticket.Subject, ticket.Status));
            }
        }

        counters.Increment(SupportCounters.ReasonRefsResolved, resolved.Count);
        counters.Increment(SupportCounters.ReasonRefsUnresolvable, ids.Count - resolved.Count);
        await audit.AppendAsync(
            SupportAuditKinds.ReasonResolve, viewer,
            new Dictionary<string, string>
            {
                ["resolved"] = resolved.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["unresolvable"] = (ids.Count - resolved.Count).ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, ct)
            .ConfigureAwait(false);
        return resolved;
    }

    public ValueTask<TicketResult> CreateFromReasonAsync(NewTicket request, Principal actor, CancellationToken ct) =>
        tickets.CreateAsync(request, actor, ct);

    /// <summary>Every distinct well-formed ticket id in the text, in order of appearance. Case is ignored.</summary>
    public static IEnumerable<TicketId> Extract(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var seen = new HashSet<TicketId>();
        foreach (Match m in TicketIdPattern().Matches(text))
        {
            if (TicketId.TryParse(m.Value, out var id) && seen.Add(id))
            {
                yield return id;
            }
        }
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])TKT-[0-9A-Za-z]{12}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TicketIdPattern();
}
