using System.Globalization;
using System.Net;
using System.Text;

namespace Bazaar.Server.Status.Http;

/// <summary>
/// The minimal HTML view of <c>GET /status</c> (doc 02). It shows the same fields as the JSON, escaped, with inline style only: no script,
/// no external resource, no form. It follows the browser's light or dark setting.
/// </summary>
public static class StatusPage
{
    /// <summary>Renders the page. Every value is HTML-encoded.</summary>
    public static string Render(string version, string? codename, DateTimeOffset? startedAt, long uptimeSeconds, IEnumerable<string> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<title>Bazaar server status</title><style>")
            .Append(":root{color-scheme:light dark;--bg:#f5f6f8;--fg:#1c1e21;--card:#fff;--line:#d0d4d9;--dim:#5b6470}")
            .Append("@media(prefers-color-scheme:dark){:root{--bg:#0d0f14;--fg:#e6e8eb;--card:#151922;--line:#262c38;--dim:#9aa3b0}}")
            .Append("body{margin:0;font:16px/1.5 system-ui,sans-serif;background:var(--bg);color:var(--fg)}")
            .Append("main{max-width:44rem;margin:0 auto;padding:1.5rem 1rem}h1{font-size:1.25rem;margin:0 0 1rem}")
            .Append(".card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:1rem 1.25rem;margin-bottom:1rem}")
            .Append("dl{display:grid;grid-template-columns:max-content 1fr;gap:.35rem 1rem;margin:0}dt{color:var(--dim)}dd{margin:0;overflow-wrap:anywhere}")
            .Append("ul{margin:0;padding-left:1.1rem}li{margin:.2rem 0}")
            .Append("</style></head><body><main><h1>Bazaar server status</h1><section class=\"card\"><dl>");
        Row(html, "Version", version);
        Row(html, "Release", codename ?? string.Empty);
        Row(html, "Started", startedAt?.ToString("u", CultureInfo.InvariantCulture) ?? "starting");
        Row(html, "Uptime", Uptime(uptimeSeconds));
        html.Append("</dl></section><section class=\"card\"><h2 style=\"font-size:1rem;margin:0 0 .5rem\">Providers</h2><ul>");
        var any = false;
        foreach (var line in providers)
        {
            any = true;
            html.Append("<li>").Append(WebUtility.HtmlEncode(line)).Append("</li>");
        }

        if (!any)
        {
            html.Append("<li>None reported.</li>");
        }

        html.Append("</ul></section></main></body></html>");
        return html.ToString();
    }

    private static void Row(StringBuilder html, string name, string value) =>
        html.Append("<dt>").Append(WebUtility.HtmlEncode(name)).Append("</dt><dd>").Append(WebUtility.HtmlEncode(value)).Append("</dd>");

    private static string Uptime(long seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalDays >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalDays}d {span.Hours}h {span.Minutes}m")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes}m {span.Seconds}s");
    }
}
