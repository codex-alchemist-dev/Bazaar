using System.Text;
using Bazaar.Server.Playtest.Abstractions;

namespace Bazaar.Server.Playtest.Host;

/// <summary>
/// Renders a finished run as a deterministic Markdown report (doc 26 section 7). The state dump came from an untrusted game, so every value is
/// shown as inert text: control characters are dropped, backticks are replaced, and the dump sits in a fenced block whose fence no value can
/// close. The note is capped at <see cref="MaxBodyCharacters"/>.
/// </summary>
public static class PlaytestNoteRenderer
{
    public const int MaxBodyCharacters = 200_000;
    public const int MaxEntriesShown = 500;

    public static string Render(PlaytestNoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sb = new StringBuilder();
        sb.Append("Playtest run `").Append(request.RunId.ToString("D")).Append("` of scenario `").Append(Sanitize(request.ScenarioId, 64)).AppendLine("`.");
        sb.AppendLine();
        sb.Append("Status: **").Append(request.Status).AppendLine("**. Findings become cards only when the owner marks them; this note weighs 0 in reputation.");
        sb.AppendLine();
        sb.AppendLine("## Assertions");
        sb.AppendLine();
        if (request.Assertions.Count == 0)
        {
            sb.AppendLine("None declared.");
        }

        foreach (var a in request.Assertions)
        {
            sb.Append("- ").Append(a.Passed ? "PASS" : "FAIL").Append(' ').Append(Sanitize(a.AssertionId, 128));
            if (!a.Passed)
            {
                sb.Append(" (actual: ").Append(a.Actual is null ? "missing" : "`" + Sanitize(a.Actual, 256) + "`").Append(')');
            }

            sb.AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine("## State dump");
        sb.AppendLine();
        sb.AppendLine("````text");
        var shown = 0;
        foreach (var (key, value) in request.StateDump.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (shown++ >= MaxEntriesShown)
            {
                sb.Append("... ").Append(request.StateDump.Count - MaxEntriesShown).AppendLine(" more entries not shown");
                break;
            }

            sb.Append(Sanitize(key, 128)).Append(" = ").AppendLine(Sanitize(value, 512));
        }

        sb.AppendLine("````");
        var text = sb.ToString();
        return text.Length <= MaxBodyCharacters ? text : text[..MaxBodyCharacters];
    }

    private static string Sanitize(string value, int max)
    {
        var sb = new StringBuilder(Math.Min(value.Length, max));
        foreach (var c in value)
        {
            if (sb.Length >= max)
            {
                break;
            }

            sb.Append(char.IsControl(c) ? ' ' : c == '`' ? '\'' : c);
        }

        return sb.ToString();
    }
}
