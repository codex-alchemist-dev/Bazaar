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
    internal static Control Status(KodoStatusPane pane)
    {
        if (pane.Model is not { } model)
        {
            return Unavailable(pane.UnavailableText);
        }

        var view = KodoLiveSource.KeepFresh(new KodoStatusView(model), model.Session);
        pane.OutcomeChanged += (_, _) =>
        {
            view.Outcome = pane.ControlOutcome;
            view.Refresh();
        };
        return view;
    }

    internal static Control Fleet(KodoFleetPane pane) =>
        pane.Model is { } model ? new KodoFleetView(model) : Unavailable(pane.UnavailableText);

    private static StackPanel Unavailable(string? text)
    {
        var message = text ?? KodoPaneText.NotConnected;
        var block = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        KodoViewParts.Name(block, message);
        var panel = KodoViewParts.Inset(new StackPanel());
        panel.Children.Add(block);
        return panel;
    }
}
