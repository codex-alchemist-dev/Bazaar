using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// The presence dot in a message row: one hue token per presence label (docs/design/93, hue family; docs/design/23 labels), with the
/// accent colour for a label outside the list. The label is the tooltip and the accessible name, so colour is never the only signal.
/// </summary>
public sealed class ChatPresenceDot : Ellipse
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ChatPresenceDot, string?>(nameof(Label));

    public static readonly StyledProperty<int> HueProperty = AvaloniaProperty.Register<ChatPresenceDot, int>(nameof(Hue), -1);

    public ChatPresenceDot()
    {
        Width = 8;
        Height = 8;
        VerticalAlignment = VerticalAlignment.Center;
        BindHue();
    }

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>The hue token index, 0 to 11; -1 takes the accent colour.</summary>
    public int Hue
    {
        get => GetValue(HueProperty);
        set => SetValue(HueProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty)
        {
            ToolTip.SetTip(this, Label);
            AutomationProperties.SetName(this, Label is null ? null : "Presence: " + Label);
        }
        else if (change.Property == HueProperty)
        {
            BindHue();
        }
    }

    private void BindHue() =>
        ThemeBinding.BindBrush(this, FillProperty, Hue is >= 0 and < 12
            ? "color.hue." + Hue.ToString(CultureInfo.InvariantCulture)
            : "color.accent.default");
}
