using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// The tap target around a small pressable piece of chat: the message avatar and the "edited" caption. It takes exactly its content's
/// size in the layout, so nothing around it moves and the content is drawn where it was. In phone UI (<see cref="ThemeVisuals.IsPhoneProperty"/>)
/// it answers touches over at least <see cref="ThemeVisuals.PhoneMinTarget"/> square, centred on the content (doc 101 section 6.1
/// Targets; doc 93: 48 dp minimum). The extra area is clear and spills over the space around the content, and over the edge of a
/// neighbouring message (<see cref="ChatMessageRow"/> lets an edited row's caption spill there). The spill takes a touch on the
/// neighbour's surface and text, but gives way to a button or field the neighbour draws there, and to the neighbour's own target where
/// that target's content is nearer. Off the phone it is exactly its content, so the desktop is unchanged.
/// </summary>
public sealed class ChatTouchTarget : Border, ICustomHitTest
{
    /// <summary>Wraps <paramref name="content"/>, which is centred in the target.</summary>
    public ChatTouchTarget(Control content)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        Child = content;
        // Clear, not null, so the target is a surface a touch can land on.
        Background = ChatVisuals.Clear;
    }

    /// <summary>
    /// True when a touch at <paramref name="point"/> (in the target's own coordinates) belongs to this target: on its area, and, where the
    /// area lies over another message, not on a button or field that message draws there, nor nearer to that message's own target.
    /// </summary>
    public bool HitTest(Point point)
    {
        // Avalonia 12's compositor passes the point in the visual's own coordinates (the interface's doc still says global); the
        // headless tests pin this down.
        if (!new Rect(Bounds.Size).Contains(point)) return false;
        double own = Distance(this, point, this);
        if (own <= 0) return true;
        if (this.FindAncestorOfType<ListBoxItem>() is not { } row || row.GetVisualParent() is not { } list) return true;
        // Only the messages under the point are asked, so a target that gives way leaves the touch to one of them, never to its own
        // message's surface.
        foreach (var item in list.GetVisualChildren().OfType<ListBoxItem>())
        {
            if (ReferenceEquals(item, row) || !item.IsEffectivelyVisible || !Contains(this, point, item)) continue;
            if (item.GetVisualDescendants().OfType<Control>().Any(c => Claims(c, point, own))) return false;
        }

        return true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVisuals.IsPhoneProperty) InvalidateArrange();
    }

    // The layout slot is the content's own size; on the phone the target grows around its centre to the minimum, and the content, centred,
    // stays where the slot put it.
    protected override void ArrangeCore(Rect finalRect)
    {
        if (ThemeVisuals.GetIsPhone(this))
        {
            // Whole pixels on each side, so the centred content is not nudged half a pixel by layout rounding.
            double x = Math.Max(0, Math.Ceiling((ThemeVisuals.PhoneMinTarget - finalRect.Width) / 2));
            double y = Math.Max(0, Math.Ceiling((ThemeVisuals.PhoneMinTarget - finalRect.Height) / 2));
            finalRect = finalRect.Inflate(new Thickness(x, y));
        }

        base.ArrangeCore(finalRect);
    }

    // True when the control, in another message, should have the touch at the point (in this target's coordinates) rather than this
    // target's spill, which is <paramref name="own"/> away from this target's content: a button (toggles included) or a field on the
    // point, or a target whose area holds the point and whose content is nearer.
    private bool Claims(Control control, Point point, double own) => control.IsEffectivelyVisible && control.IsHitTestVisible && control switch
    {
        ChatTouchTarget other => Contains(this, point, other) && Distance(other, point, this) < own,
        Button or TextBox => Contains(this, point, control),
        _ => false,
    };

    // How far the point (in the coordinates of <paramref name="from"/>) is from the target's content; 0 on it.
    private static double Distance(ChatTouchTarget target, Point point, Visual from)
    {
        if (target.Child is not { } content || from.TranslatePoint(point, content) is not { } p) return double.MaxValue;
        double dx = Math.Max(0, Math.Max(-p.X, p.X - content.Bounds.Width));
        double dy = Math.Max(0, Math.Max(-p.Y, p.Y - content.Bounds.Height));
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    // True when the point, in the target's coordinates, lies on the control.
    private static bool Contains(ChatTouchTarget target, Point point, Visual control) =>
        target.TranslatePoint(point, control) is { } local && new Rect(control.Bounds.Size).Contains(local);
}
