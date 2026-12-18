using Bazaar.Server.Constellation.Memory.Notes;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>Removes text the secret scanner would refuse before a working context is mirrored into a note (the note write must not fail on tool output).</summary>
internal static class SecretRedactor
{
    private const string _lineMarker = "[line withheld: it looked like a secret]";
    private const string _textMarker = "[text withheld: it looked like a secret]";

    public static string Redact(string text)
    {
        if (!SecretScanner.ContainsSecret(text))
            return text;
        var lines = text.Split('\n').Select(l => SecretScanner.ContainsSecret(l) ? _lineMarker : l);
        var joined = string.Join('\n', lines);
        // A secret that spans lines (a key block) is not caught line by line: withhold the whole text then.
        return SecretScanner.ContainsSecret(joined) ? _textMarker : joined;
    }
}
