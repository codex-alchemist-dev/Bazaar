using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Renders the static bundle (doc 77 section 7.1): <c>index.html</c>, <c>status.css</c>, <c>freshness.js</c>, <c>status.json</c>,
/// <c>status.json.sig</c> (when signed), <c>feed.atom</c>, <c>history/yyyy-mm.json</c> and the public key document. Pure: it takes the
/// public DTOs only. The page loads no external font, script or image, states the generated and valid-until times in plain text, and
/// is readable with scripts off.
/// </summary>
public static class SnapshotRenderer
{
    public const string StaleText = "This page may be out of date. If the generated time below is old, the service may be down or unreachable.";
    public const string KeyDocumentPath = ".well-known/bazaar-status-key.json";

    public static SnapshotBundle Render(
        PublicSnapshot snapshot,
        IReadOnlyList<PublicIncident> history,
        string bundleId,
        SnapshotSignature? signature = null,
        ReadOnlyMemory<byte> keyDocument = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(history);
        var files = new List<SnapshotFile>
        {
            File("status.css", Encoding.UTF8.GetBytes(_css), "text/css; charset=utf-8"),
            File("freshness.js", Encoding.UTF8.GetBytes(_freshnessScript), "text/javascript; charset=utf-8"),
            File("status.json", SnapshotJson.Write(snapshot), "application/json"),
            File("feed.atom", Encoding.UTF8.GetBytes(Atom(snapshot)), "application/atom+xml; charset=utf-8"),
        };

        foreach (var month in history.Where(i => i.ResolvedAt is not null).GroupBy(i => i.ResolvedAt!.Value.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            files.Add(File($"history/{month.Key}.json", SnapshotJson.WriteHistory(month.Key, [.. month.OrderBy(i => i.StartedAt)]), "application/json"));
        }

        if (signature is not null)
        {
            files.Add(File("status.json.sig", Encoding.UTF8.GetBytes(SignatureText(signature)), "text/plain; charset=utf-8"));
        }

        if (!keyDocument.IsEmpty)
        {
            files.Add(File(KeyDocumentPath, keyDocument.ToArray(), "application/json"));
        }

        // The index is listed last: a sink flips it last so a reader never sees a page ahead of its data (doc 77 section 7.3).
        files.Add(File("index.html", Encoding.UTF8.GetBytes(Html(snapshot, signature is not null)), "text/html; charset=utf-8"));
        return new SnapshotBundle(bundleId, snapshot.GeneratedAt, snapshot.ValidUntil, files);
    }

    /// <summary>The page past its valid-until time with nobody to refresh it: every component is shown as degraded, "status unknown", never green.</summary>
    public static PublicSnapshot MarkStale(PublicSnapshot snapshot, DateTimeOffset now) =>
        now <= snapshot.ValidUntil
            ? snapshot
            : snapshot with
            {
                Components =
                [
                    .. snapshot.Components.Select(c => c with { State = ComponentState.Degraded, Reason = ComponentAggregator.UnknownReason }),
                ],
            };

    private static string SignatureText(SnapshotSignature signature) =>
        $"alg={signature.Algorithm}\nkey={signature.KeyId}\nsig={Convert.ToBase64String(signature.Signature)}\n";

    private static SnapshotFile File(string path, byte[] bytes, string contentType) =>
        new(path, bytes, contentType, Convert.ToHexStringLower(SHA256.HashData(bytes)));

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private static string StateLabel(ComponentState s) => s switch
    {
        ComponentState.Operational => "Operational",
        ComponentState.Degraded => "Degraded",
        ComponentState.Outage => "Outage",
        _ => "Maintenance",
    };

    private static string PhaseLabel(IncidentPhase p) => p switch
    {
        IncidentPhase.Investigating => "Investigating",
        IncidentPhase.Identified => "Identified",
        IncidentPhase.Monitoring => "Monitoring",
        _ => "Resolved",
    };

    private static string At(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static string Html(PublicSnapshot s, bool signed)
    {
        var names = s.Components.ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(i => E(names.GetValueOrDefault(i, i))));
        var uptime = s.Uptime.Where(u => u.Permyriad is not null).ToDictionary(u => u.ComponentId, u => u.Permyriad!.Value, StringComparer.Ordinal);

        var sb = new StringBuilder();
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<meta name=\"robots\" content=\"noindex\">\n");
        sb.Append(CultureInfo.InvariantCulture, $"<title>{E(s.Title)}</title>\n<link rel=\"stylesheet\" href=\"status.css\">\n");
        sb.Append("<link rel=\"alternate\" type=\"application/atom+xml\" href=\"feed.atom\" title=\"Incident updates\">\n</head>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<body data-valid-until=\"{SnapshotJson.Time(s.ValidUntil)}\">\n<main>\n<h1>{E(s.Title)}</h1>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<p id=\"stale\" role=\"alert\" hidden>{E(StaleText)}</p>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"fresh\">Generated at {At(s.GeneratedAt)}. Valid until {At(s.ValidUntil)}. If this time is old, the service may be down or unreachable.</p>\n");

        sb.Append("<h2>Components</h2>\n<ul class=\"components\">\n");
        foreach (var c in s.Components)
        {
            var up = uptime.TryGetValue(c.Id, out var p) ? $" <span class=\"uptime\">{p / 100}.{p % 100:00}% uptime</span>" : string.Empty;
            var reason = string.IsNullOrEmpty(c.Reason) ? string.Empty : $" <span class=\"reason\">({E(c.Reason)})</span>";
            sb.Append(CultureInfo.InvariantCulture, $"<li><span class=\"name\">{E(c.Name)}</span> <span class=\"state {SnapshotJson.StateName(c.State)}\" data-state=\"{SnapshotJson.StateName(c.State)}\">{StateLabel(c.State)}</span>{reason}{up}</li>\n");
        }

        sb.Append("</ul>\n");
        if (s.Uptime.Any(u => u.Permyriad is not null))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"note\">Uptime is measured over the last {s.UptimeWindowDays} days. Scheduled maintenance is not counted.</p>\n");
        }

        var open = s.Incidents.Where(i => i.ResolvedAt is null).OrderByDescending(i => i.StartedAt).ToList();
        sb.Append("<h2>Current incidents</h2>\n");
        if (open.Count == 0)
        {
            sb.Append("<p>No incidents are reported.</p>\n");
        }

        foreach (var i in open)
        {
            AppendIncident(sb, i, Names);
        }

        if (s.Maintenance.Count > 0)
        {
            sb.Append("<h2>Scheduled maintenance</h2>\n<ul>\n");
            foreach (var m in s.Maintenance.OrderBy(m => m.StartsAt))
            {
                sb.Append(CultureInfo.InvariantCulture, $"<li><strong>{E(m.Title)}</strong> ({Names(m.ComponentIds)}): {At(m.StartsAt)} to {At(m.EndsAt)}</li>\n");
            }

            sb.Append("</ul>\n");
        }

        var resolved = s.Incidents.Where(i => i.ResolvedAt is not null).OrderByDescending(i => i.ResolvedAt).ToList();
        if (resolved.Count > 0)
        {
            sb.Append("<h2>Past incidents, last 14 days</h2>\n");
            foreach (var i in resolved)
            {
                AppendIncident(sb, i, Names);
            }
        }

        if (!string.IsNullOrEmpty(s.Footer))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<footer>{E(s.Footer)}</footer>\n");
        }

        if (signed)
        {
            sb.Append("<p class=\"note\">The data of this page is signed: see status.json.sig.</p>\n");
        }

        if (!string.IsNullOrEmpty(s.Version))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"note\">Version {E(s.Version)}</p>\n");
        }

        sb.Append("</main>\n<script src=\"freshness.js\" defer></script>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static void AppendIncident(StringBuilder sb, PublicIncident i, Func<IEnumerable<string>, string> names)
    {
        sb.Append(CultureInfo.InvariantCulture, $"<article class=\"incident\">\n<h3>{E(i.Title)} <span class=\"phase\">{PhaseLabel(i.Phase)}</span></h3>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<p class=\"note\">Affects: {names(i.ComponentIds)}. Started {At(i.StartedAt)}.</p>\n<ul>\n");
        foreach (var u in i.Updates.OrderByDescending(u => u.At))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<li><strong>{PhaseLabel(u.Phase)}</strong> {At(u.At)}: {E(u.Message)}</li>\n");
        }

        sb.Append("</ul>\n</article>\n");
    }

    private static string Atom(PublicSnapshot s)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<feed xmlns=\"http://www.w3.org/2005/Atom\">\n");
        sb.Append(CultureInfo.InvariantCulture, $"<id>urn:bazaar-status:feed</id>\n<title>{E(s.Title)}</title>\n<updated>{SnapshotJson.Time(s.GeneratedAt)}</updated>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<author><name>{E(s.Title)}</name></author>\n");
        foreach (var i in s.Incidents.OrderByDescending(i => i.StartedAt))
        {
            var seq = 0;
            foreach (var u in i.Updates.OrderBy(u => u.At))
            {
                seq++;
                sb.Append(CultureInfo.InvariantCulture, $"<entry>\n<id>urn:bazaar-status:{i.Id:D}:{seq}</id>\n<title>{E(i.Title)}: {PhaseLabel(u.Phase)}</title>\n<updated>{SnapshotJson.Time(u.At)}</updated>\n<content type=\"text\">{E(u.Message)}</content>\n</entry>\n");
            }
        }

        sb.Append("</feed>\n");
        return sb.ToString();
    }

    private const string _freshnessScript =
        "(function () {\n" +
        "  var valid = Date.parse(document.body.getAttribute('data-valid-until'));\n" +
        "  if (isNaN(valid) || Date.now() <= valid) { return; }\n" +
        "  var banner = document.getElementById('stale');\n" +
        "  if (banner) { banner.hidden = false; }\n" +
        "  var states = document.querySelectorAll('[data-state]');\n" +
        "  for (var i = 0; i < states.length; i++) { states[i].textContent = 'Unknown'; states[i].className = 'state unknown'; }\n" +
        "})();\n";

    private const string _css =
        "body{font-family:system-ui,sans-serif;margin:0;background:#fff;color:#1a1a1a}\n" +
        "main{max-width:48rem;margin:0 auto;padding:1rem}\n" +
        "ul.components{list-style:none;padding:0}\n" +
        "ul.components li{padding:.5rem 0;border-bottom:1px solid #ddd}\n" +
        ".state{font-weight:600;padding:0 .4rem;border:1px solid currentColor;border-radius:.25rem}\n" +
        ".state.operational{color:#0a6b2d}.state.degraded{color:#8a5a00}.state.outage{color:#b00020}.state.maintenance{color:#005a9c}.state.unknown{color:#555}\n" +
        ".note,.fresh,.uptime,.reason{color:#444;font-size:.9rem}\n" +
        "#stale{border:2px solid #8a5a00;padding:.5rem;font-weight:600}\n" +
        "footer{margin-top:2rem;color:#444;font-size:.9rem}\n" +
        "@media (prefers-color-scheme:dark){body{background:#111;color:#eee}.note,.fresh,.uptime,.reason,footer{color:#bbb}.state.operational{color:#5fd38a}.state.degraded{color:#f0b64a}.state.outage{color:#ff7a8a}.state.maintenance{color:#7ab8ff}.state.unknown{color:#bbb}ul.components li{border-color:#333}}\n";
}
