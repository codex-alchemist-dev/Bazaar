using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Interrupts;

/// <summary>
/// A small reusable indicator of an agent's interrupt stack. Bind <see cref="Model"/>; at depth 0 the control is hidden
/// and empty. Heads and the presence chip embed it. Colours, sizes and spacing come from theme tokens, never fixed values: a small
/// caption on a hairline at the control radius.
/// </summary>
public sealed class StackIndicator : Border
{
    public static readonly StyledProperty<StackIndicatorViewModel?> ModelProperty =
        AvaloniaProperty.Register<StackIndicator, StackIndicatorViewModel?>(nameof(Model));

    static StackIndicator()
    {
        ModelProperty.Changed.AddClassHandler<StackIndicator>((indicator, _) => indicator.Refresh());
    }

    public StackIndicator()
    {
        BorderThickness = new Thickness(1);
        ThemeBinding.BindBrush(this, BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(this, "radius.sm");
        ThemeBinding.BindLength(this, "space.xs", pad => Padding = new Thickness(pad, 0));
        Refresh();
    }

    public StackIndicatorViewModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    private void Refresh()
    {
        var model = Model ?? StackIndicatorViewModel.Empty;
        IsVisible = model.IsVisible;
        Child = model.IsVisible ? Parts(model) : null;
        AutomationProperties.SetName(this, model.AccessibleName);
    }

    // The depth, the top source and the over-limit warning each get their own caption instead of one joined meta string
    // (doc 101 section 1.1). The over-limit warning reads in the danger text colour, and is a word, so colour is not the only signal.
    private static StackPanel Parts(StackIndicatorViewModel model)
    {
        var parts = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal };
        ThemeBinding.BindLength(parts, "space.xs", space => parts.Spacing = space);
        parts.Children.Add(Caption($"Interrupt {model.Depth}/{AgentInterruptStack.MaxDepth}", "color.text.secondary"));
        parts.Children.Add(Caption(StackIndicatorViewModel.SourceLabel(model.TopSource), "color.text.muted"));
        if (model.IsOverLimit)
        {
            parts.Children.Add(Caption("Stack over limit", "color.text.danger"));
        }

        return parts;
    }

    private static TextBlock Caption(string text, string colourToken)
    {
        var caption = new TextBlock { Text = text, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center };
        ThemeBinding.BindLength(caption, "font.size.caption", size => caption.FontSize = size);
        ThemeBinding.BindBrush(caption, TextBlock.ForegroundProperty, colourToken);
        return caption;
    }
}
