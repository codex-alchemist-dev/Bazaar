using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat.Attachments.Avalonia;

/// <summary>
/// The attachment module's small pieces (doc 101 section 1.1): line icons for the kinds and actions, quiet icon buttons, the chip
/// surface and the neutral state pill. Tokens only; colour stays with people, so states are words in an outline.
/// </summary>
internal static class AttachmentVisuals
{
    /// <summary>The icon for an attachment kind: a card, a pull request, a Vault doc, a file, or a link for anything else.</summary>
    public static IconKind KindIcon(ChatAttachment attachment) => attachment.Kind switch
    {
        "task" => IconKind.Board,
        "pr" => IconKind.PullRequest,
        "vault_doc" => IconKind.Vault,
        "blob" => IconKind.Attach,
        _ => IconKind.Link,
    };

    /// <summary>A decorative line icon in the secondary text colour.</summary>
    public static BazaarIcon Icon(IconKind kind, double size = ThemeVisuals.BodySize)
    {
        var icon = new BazaarIcon { Kind = kind, Size = size, IsDecorative = true, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.secondary");
        return icon;
    }

    /// <summary>A square quiet button holding one icon, named for the accessibility tree, padded by <paramref name="padToken"/> all round.</summary>
    public static Button IconButton(IconKind kind, string name, double size = ThemeVisuals.BodySize + 2, string padToken = "space.sm")
    {
        var button = new Button { Content = Icon(kind, size), VerticalAlignment = VerticalAlignment.Center };
        button.Classes.Add("subtle");
        ThemeBinding.BindLength(button, padToken, x => button.Padding = new Thickness(x));
        ThemeBinding.BindLength(button, "radius.sm", r => button.CornerRadius = new CornerRadius(r));
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>A quiet button with an icon and a word, such as the card and file choices.</summary>
    public static Button IconTextButton(IconKind kind, string text, string name)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { Icon(kind), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
        ThemeBinding.BindLength(row, "space.sm", x => row.Spacing = x);
        var button = ThemeVisuals.Secondary(new Button { Content = row });
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>The chip surface: the raised step with a hairline, the control radius and small padding.</summary>
    public static Border Chip(Control child)
    {
        var border = new Border { Child = child, BorderThickness = new Thickness(1) };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.sm");
        ThemeBinding.BindPadding(border, "space.sm", "space.xs");
        return border;
    }

    /// <summary>A card's column as a word in a quiet outline pill, in the secondary text colour.</summary>
    public static Border StateWord(string word)
    {
        var label = new TextBlock { Text = word, FontSize = ThemeVisuals.LabelSize, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.secondary");
        var pill = new Border { Child = label, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(pill, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindLength(pill, "space.sm", h => pill.Padding = new Thickness(h, 0));
        pill.SizeChanged += (_, e) => pill.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return pill;
    }

    /// <summary>A title in primary text, medium weight, one line with an ellipsis.</summary>
    public static TextBlock Title(string text, double maxWidth)
    {
        var title = new TextBlock
        {
            Text = text,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = maxWidth,
        };
        ThemeBinding.BindBrush(title, TextBlock.ForegroundProperty, "color.text.primary");
        return title;
    }
}
