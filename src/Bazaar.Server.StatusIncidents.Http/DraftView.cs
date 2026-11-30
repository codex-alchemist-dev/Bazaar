using System.Security.Cryptography;
using System.Text;
using Bazaar.Contracts.StatusIncidents;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Http;

/// <summary>
/// Reads an incident's draft state for the pane and builds the preview (docs/design/77 sections 5 layer 3 and 6.5). A draft is the latest
/// revision of each update whose state is <see cref="UpdateState.Draft"/>. The preview hash is the hash the incident service asks the
/// approval gate to bind (title and the pending messages joined by a newline), so the hash a person saw is the hash of the bytes that go out.
/// </summary>
internal static class DraftView
{
    private const string _removed = "[removed]";

    /// <summary>The latest revision of every update, in seq order.</summary>
    public static IReadOnlyList<IncidentUpdate> Latest(IReadOnlyList<IncidentUpdate> rows) =>
        [.. rows.GroupBy(r => r.Seq).Select(g => g.OrderByDescending(r => r.Revision).First()).OrderBy(r => r.Seq)];

    public static IReadOnlyList<IncidentUpdate> Pending(IReadOnlyList<IncidentUpdate> rows) =>
        [.. Latest(rows).Where(r => r.State == UpdateState.Draft)];

    public static bool IsLive(StatusIncident incident) => incident.State is IncidentState.Draft or IncidentState.Published;

    public static DraftIncidentDto ToDto(StatusIncident incident, IReadOnlyList<IncidentUpdate> updates, IReadOnlyDictionary<string, string> names) => new(
        incident.Id,
        incident.Title,
        StatusTokenMap.Origin(incident.Origin),
        [.. incident.ComponentIds.Select(id => names.TryGetValue(id, out var name) ? name : id)],
        [.. updates.Select(u => new DraftUpdateDto(u.Seq, StatusTokenMap.Phase(u.Phase), u.Message))]);

    /// <summary>Lower-case hex SHA-256 of the title and the pending messages, joined by a newline.</summary>
    public static string ContentHash(StatusIncident incident, IReadOnlyList<IncidentUpdate> pending) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', new[] { incident.Title }.Concat(pending.Select(p => p.Message))))));

    /// <summary>
    /// The public text of the incident as it would read after publishing (title, then every published update, then the pending ones), and
    /// the diff from what is public now: a space for text already public, <c>+</c> for what this publish adds.
    /// </summary>
    public static (string PublicText, DiffLineDto[] Diff) Render(StatusIncident incident, IReadOnlyList<IncidentUpdate> rows)
    {
        var lines = new List<DiffLineDto> { new(incident.State == IncidentState.Draft ? "+" : " ", incident.Title) };
        foreach (var update in Latest(rows))
        {
            var text = update.State switch
            {
                UpdateState.Redacted => _removed,
                _ => update.Message,
            };
            lines.Add(new DiffLineDto(update.State == UpdateState.Draft ? "+" : " ", $"{StatusTokenMap.Phase(update.Phase)}: {text}"));
        }

        return (string.Join('\n', lines.Select(l => l.Text)), [.. lines]);
    }
}
