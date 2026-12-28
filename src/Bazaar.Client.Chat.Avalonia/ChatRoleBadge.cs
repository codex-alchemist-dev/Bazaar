using Avalonia;
using Avalonia.Controls;

namespace Bazaar.Client.Chat;

/// <summary>
/// A role or model badge in a group header: the words in a quiet outline pill (<see cref="ChatVisuals.QuietPill"/>). Badges stay
/// neutral (doc 101 section 1.1: colour belongs to people), and the words carry the meaning.
/// </summary>
public sealed class ChatRoleBadge : Decorator
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<ChatRoleBadge, string?>(nameof(Text));

    private readonly TextBlock _text = new();

    public ChatRoleBadge()
    {
        Pill = ChatVisuals.QuietPill(_text);
        Child = Pill;
        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
    }

    /// <summary>The words in the badge, such as <c>engineer</c> or <c>Sonnet 5.5</c>.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The outline pill, for tests.</summary>
    public Border Pill { get; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) _text.Text = Text;
    }
}
