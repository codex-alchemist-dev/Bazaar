namespace Bazaar.Skills;

/// <summary>Reads the one-line description of a <c>SKILL.md</c>.</summary>
public static class SkillText
{
    private const int _maxDescription = 200;

    /// <summary>Decodes a skill file as UTF-8 and drops a leading byte-order mark.</summary>
    public static string Decode(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = System.Text.Encoding.UTF8.GetString(content);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    /// <summary>The front-matter <c>description:</c> when there is one, else the first line that is neither blank nor a heading, cut to 200 characters.</summary>
    public static string? Description(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var i = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
            {
                if (lines[i].StartsWith("description:", StringComparison.Ordinal))
                {
                    return Cut(lines[i]["description:".Length..].Trim().Trim('"', '\''));
                }
            }

            i++;
        }

        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                return Cut(line);
            }
        }

        return null;
    }

    private static string? Cut(string text) =>
        text.Length == 0 ? null : text.Length <= _maxDescription ? text : text[.._maxDescription];
}
