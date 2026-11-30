namespace Bazaar.Client.LayoutHost;

/// <summary>The name a person sees for a pane kind: on its tab and above its body. Kinds are ids ("bazaar.vault-search"), never shown raw.</summary>
public static class PaneTitles
{
    private static readonly Dictionary<string, string> _known = new(StringComparer.Ordinal)
    {
        ["bazaar.gc"] = "Chats",
        ["bazaar.dashboard"] = "Dashboard",
        ["bazaar.constellation"] = "Constellation",
        ["bazaar.vault-search"] = "Vault",
    };

    /// <summary>The title for <paramref name="kind"/>: a known name, else its last dotted segment in sentence case ("git.prs" gives "Prs").</summary>
    public static string For(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if (_known.TryGetValue(kind, out string? known))
        {
            return known;
        }

        string last = kind[(kind.LastIndexOf('.') + 1)..].Replace('-', ' ').Replace('_', ' ');
        return last.Length == 0 ? kind : char.ToUpperInvariant(last[0]) + last[1..];
    }
}
