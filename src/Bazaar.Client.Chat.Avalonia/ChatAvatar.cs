using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>A round avatar: initials on a circle in one of the theme's hue tokens (<c>color.hue.0</c> to <c>color.hue.11</c>).</summary>
public sealed class ChatAvatar : Border
{
    public static readonly StyledProperty<string?> InitialsProperty = AvaloniaProperty.Register<ChatAvatar, string?>(nameof(Initials));

    public static readonly StyledProperty<int> HueProperty = AvaloniaProperty.Register<ChatAvatar, int>(nameof(Hue));

    private readonly TextBlock _text = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeight.SemiBold,
    };

    public ChatAvatar()
    {
        Width = 36;
        Height = 36;
        CornerRadius = new CornerRadius(18);
        VerticalAlignment = VerticalAlignment.Top;
        Child = _text;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, "Open profile");
        ThemeBinding.BindBrush(_text, TextBlock.ForegroundProperty, "color.background.base");
        BindHue();
    }

    public string? Initials
    {
        get => GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    /// <summary>The hue token index; a value outside 0 to 11 wraps.</summary>
    public int Hue
    {
        get => GetValue(HueProperty);
        set => SetValue(HueProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InitialsProperty) _text.Text = Initials;
        else if (change.Property == HueProperty) BindHue();
    }

    private void BindHue() =>
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.hue." + (((Hue % 12) + 12) % 12).ToString(System.Globalization.CultureInfo.InvariantCulture));
}
