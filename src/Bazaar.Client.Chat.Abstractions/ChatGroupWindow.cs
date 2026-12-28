using System.Globalization;

namespace Bazaar.Client.Chat.Abstractions;

/// <summary>
/// The setting <c>client.gc.group_window_min</c> (docs/design/27, GC message pipeline item 2 and Settings): consecutive messages from one
/// author within this many minutes share one header. Int minutes, default 5. The one place the default lives; heads read the value from
/// their client settings and give it to the chat view.
/// </summary>
public static class ChatGroupWindow
{
    /// <summary>The setting's key.</summary>
    public const string Key = "client.gc.group_window_min";

    /// <summary>The shipped default in minutes (doc 27 Settings table).</summary>
    public const int DefaultMinutes = 5;

    /// <summary>The shipped default as text, for a settings definition.</summary>
    public const string DefaultText = "5";

    /// <summary>The shipped default as a span.</summary>
    public static TimeSpan Default { get; } = TimeSpan.FromMinutes(DefaultMinutes);

    /// <summary>The window a stored value gives: a whole number of minutes, zero or more; anything else (missing, negative, not a number) gives <see cref="Default"/>.</summary>
    public static TimeSpan Parse(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) && minutes >= 0
            ? TimeSpan.FromMinutes(minutes)
            : Default;
}
