using System.Globalization;
using Bazaar.Client.Input;
using Bazaar.Client.Settings;

namespace Bazaar.Ex;

/// <summary>The key settings a head reads at start (doc 100 section 3.6), validated, with the defaults filled in.</summary>
/// <param name="PaletteKeys">The keys that open the palette (default <c>Space Space</c>).</param>
/// <param name="HintDelay">How long after the leader the which-key list waits (default 500 ms).</param>
/// <param name="Leader">The key the router reads as the leader (default Space).</param>
/// <param name="Warnings">One line per stored value that was refused, so the head can log why the default applies.</param>
public sealed record MnemonicKeyOptions(IReadOnlyList<KeyStroke> PaletteKeys, TimeSpan HintDelay, char Leader, IReadOnlyList<string> Warnings)
{
    /// <summary>The shipped defaults: palette on Space Space, which-key after 500 ms, Space as leader.</summary>
    public static MnemonicKeyOptions Default { get; } = new(
        [KeyStroke.OfChar(' '), KeyStroke.OfChar(' ')],
        TimeSpan.FromMilliseconds(MnemonicKeySettings.DefaultHintDelayMs),
        ' ',
        []);

    /// <summary>
    /// <c>client.clipboard_in_text_inputs</c> (doc 27, default true): in Insert mode the OS clipboard and undo keys work in text inputs.
    /// Off, the key layer swallows them there; app commands never use chords either way.
    /// </summary>
    public bool ClipboardInTextInputs { get; init; } = true;

    /// <summary>The palette keys as text (<c>"  "</c> for Space Space), the form the router matches.</summary>
    public string PaletteText => new([.. PaletteKeys.Select(k => k.Character ?? ' ')]);
}

/// <summary>
/// The client key settings of doc 100 section 3.6 and doc 27: <c>client.keys.palette</c> (a key sequence, mnemonic-only, no Ctrl,
/// validated at load), <c>client.hints.delay_ms</c> and the leader (<c>windows.keys.leader</c> on Windows, <c>client.keys.leader</c>
/// on Linux and Android). A stored value that does not validate is refused with a warning and the default applies.
/// </summary>
public static class MnemonicKeySettings
{
    public const string PaletteKey = "client.keys.palette";
    public const string HintDelayKey = "client.hints.delay_ms";

    /// <summary>Whether OS clipboard and undo keys work in text inputs in Insert mode (doc 27, doc 100 section 3.1).</summary>
    public const string ClipboardKey = "client.clipboard_in_text_inputs";

    /// <summary>The leader key's name on the Linux and Android heads.</summary>
    public const string ClientLeaderKey = "client.keys.leader";

    /// <summary>The leader key's name on the Windows head (doc 28).</summary>
    public const string WindowsLeaderKey = "windows.keys.leader";

    public const string DefaultPalette = "Space Space";
    public const int DefaultHintDelayMs = 500;
    public const string DefaultLeader = "Space";

    /// <summary>The longest which-key delay accepted; a longer one is clamped, so the list always appears eventually.</summary>
    public const int MaxHintDelayMs = 5000;

    /// <summary>The definitions to register with a head's settings store; <paramref name="leaderKey"/> is the head's leader setting name.</summary>
    public static IReadOnlyList<ClientSettingDefinition> Definitions(string leaderKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaderKey);
        return
        [
            new(PaletteKey, DefaultPalette),
            new(HintDelayKey, DefaultHintDelayMs.ToString(CultureInfo.InvariantCulture)),
            new(leaderKey, DefaultLeader),
            new(ClipboardKey, "true", ["true", "false"]),
        ];
    }

    /// <summary>Reads and validates the key settings through <paramref name="get"/> (a missing key gives null, which means the default).</summary>
    public static MnemonicKeyOptions Read(Func<string, string?> get, string leaderKey)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentException.ThrowIfNullOrWhiteSpace(leaderKey);
        var warnings = new List<string>();

        var palette = MnemonicKeyOptions.Default.PaletteKeys;
        if (get(PaletteKey) is { } paletteText && !string.IsNullOrWhiteSpace(paletteText))
        {
            if (ParseSequence(paletteText, out var keys, out var problem))
            {
                palette = keys;
            }
            else
            {
                warnings.Add($"{PaletteKey} '{paletteText}' was refused ({problem}); the palette opens with {DefaultPalette}.");
            }
        }

        var delay = DefaultHintDelayMs;
        if (get(HintDelayKey) is { } delayText && !string.IsNullOrWhiteSpace(delayText))
        {
            if (int.TryParse(delayText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms >= 0)
            {
                delay = Math.Min(ms, MaxHintDelayMs);
            }
            else
            {
                warnings.Add($"{HintDelayKey} '{delayText}' is not a whole number of milliseconds; {DefaultHintDelayMs} applies.");
            }
        }

        var leader = ' ';
        if (get(leaderKey) is { } leaderText && !string.IsNullOrWhiteSpace(leaderText))
        {
            if (ParseLeader(leaderText, out var key))
            {
                leader = key;
            }
            else
            {
                warnings.Add($"{leaderKey} '{leaderText}' was refused (use Space or one punctuation key other than : and ?); Space applies.");
            }
        }

        var clipboard = true;
        if (get(ClipboardKey) is { } clipboardText && !string.IsNullOrWhiteSpace(clipboardText))
        {
            if (bool.TryParse(clipboardText.Trim(), out var on))
            {
                clipboard = on;
            }
            else
            {
                warnings.Add($"{ClipboardKey} '{clipboardText}' is not true or false; true applies.");
            }
        }

        return new MnemonicKeyOptions(palette, TimeSpan.FromMilliseconds(delay), leader, warnings) { ClipboardInTextInputs = clipboard };
    }

    /// <summary>
    /// Parses a key label such as <c>Space Space</c> or <c>Space p</c>: words separated by spaces, each the word <c>Space</c> or one
    /// letter or digit. A chord (<c>Ctrl+P</c>, <c>Alt+x</c>) or any other key is refused, as is a first key that is a motion or reserved.
    /// </summary>
    public static bool ParseSequence(string label, out IReadOnlyList<KeyStroke> keys, out string problem)
    {
        ArgumentNullException.ThrowIfNull(label);
        keys = [];
        var parsed = new List<KeyStroke>();
        foreach (var word in label.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Contains('+', StringComparison.Ordinal))
            {
                problem = "chords such as Ctrl+P are not allowed; a palette key is typed keys only";
                return false;
            }

            if (string.Equals(word, "Space", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Add(KeyStroke.OfChar(' '));
            }
            else if (word.Length == 1 && char.IsLetterOrDigit(word[0]))
            {
                parsed.Add(KeyStroke.OfChar(word[0]));
            }
            else
            {
                problem = $"'{word}' is not Space, a letter or a digit";
                return false;
            }
        }

        if (Mnemonic.Validate(parsed) is { } invalid)
        {
            problem = invalid;
            return false;
        }

        var first = parsed[0].Character!.Value;
        if (MnemonicTable.IsReservedFirstKey(first) || MnemonicTable.RequiresCommandPrefix(first))
        {
            problem = $"'{first}' is a motion or reserved key";
            return false;
        }

        keys = parsed;
        problem = string.Empty;
        return true;
    }

    /// <summary>
    /// True for the OS clipboard and undo keys a text input owns (copy, cut, paste, undo, redo): Ctrl or Meta with c, x, v, z or y.
    /// </summary>
    public static bool IsClipboardKey(KeyStroke stroke) =>
        (stroke.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0
        && (stroke.Modifiers & KeyModifiers.Alt) == 0
        && stroke.Character is char c
        && char.ToLowerInvariant(c) is 'c' or 'x' or 'v' or 'z' or 'y';

    // Space, or one punctuation key the router does not use itself.
    private static bool ParseLeader(string text, out char leader)
    {
        var trimmed = text.Trim();
        leader = ' ';
        if (string.Equals(trimmed, "Space", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Length == 1 && char.IsPunctuation(trimmed[0]) && trimmed[0] is not ':' and not '?')
        {
            leader = trimmed[0];
            return true;
        }

        return false;
    }
}
