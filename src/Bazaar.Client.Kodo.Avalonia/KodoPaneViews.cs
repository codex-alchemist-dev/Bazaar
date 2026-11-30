using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Client.Kodo;

/// <summary>
/// The views of the Kodo panes. Each draws the existing Status or Fleet view when the head supplied its model, and otherwise the
/// pane's explicit unavailable text, so a head without Kodo never shows an empty or misleading panel.
/// </summary>
internal static class KodoPaneViews
{
    internal static Control Status(KodoStatusPane pane) =>
        pane.Model is { } model ? new KodoStatusView(model) : Unavailable(pane.UnavailableText);

    internal static Control Fleet(KodoFleetPane pane) =>
        pane.Model is { } model ? new KodoFleetView(model) : Unavailable(pane.UnavailableText);

    private static StackPanel Unavailable(string? text)
    {
        var message = text ?? KodoPaneText.NotConnected;
        var block = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        KodoViewParts.Name(block, message);
        return new StackPanel { Margin = new Thickness(16), Children = { block } };
    }
}
