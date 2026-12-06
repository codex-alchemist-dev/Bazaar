using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// The role badge in a message row: the role text on a pair of theme tokens picked by <see cref="Kind"/> (<c>owner</c>, <c>human</c>
/// or <c>agent</c>; <c>color.badge.*</c>). The text carries the meaning, so colour is never the only signal (docs/design/93).
/// </summary>
public sealed class ChatRoleBadge : Border
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<ChatRoleBadge, string?>(nameof(Text));

    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<ChatRoleBadge, string?>(nameof(Kind));

    private readonly TextBlock _text = new() { FontSize = 11 };

    public ChatRoleBadge()
    {
        CornerRadius = new CornerRadius(4);
        Padding = new Thickness(6, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Child = _text;
        BindKind();
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary><c>owner</c>, <c>human</c> or anything else for an agent.</summary>
    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) _text.Text = Text;
        else if (change.Property == KindProperty) BindKind();
    }

    private void BindKind()
    {
        // The human badge shares the system pair; owner and agent have their own (ThemeTokens).
        string pair = Kind switch { "owner" => "owner", "human" => "system", _ => "agent" };
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.badge." + pair + ".background");
        ThemeBinding.BindBrush(_text, TextBlock.ForegroundProperty, "color.badge." + pair + ".text");
    }
}
