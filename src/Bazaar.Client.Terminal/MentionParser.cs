namespace Bazaar.Client.Terminal;

/// <summary>Finds the members a typed line mentions as <c>@Name</c>, so a send carries real mentions and wakes agents (doc 02).</summary>
public static class MentionParser
{
    /// <summary>Ids of members named as <c>@Name</c> (case-insensitive, whole word) in <paramref name="text"/>, without repeats.</summary>
    public static IReadOnlyList<Guid> Parse(string text, IReadOnlyDictionary<Guid, Speaker> members)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(members);
        var found = new List<Guid>();
        foreach (var (id, speaker) in members)
        {
            if (string.IsNullOrWhiteSpace(speaker.Name))
                continue;
            var needle = "@" + speaker.Name;
            var at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var end = at + needle.Length;
                if (end == text.Length || !char.IsLetterOrDigit(text[end]))
                {
                    found.Add(id);
                    break;
                }

                at = end;
            }
        }

        return found;
    }
}
