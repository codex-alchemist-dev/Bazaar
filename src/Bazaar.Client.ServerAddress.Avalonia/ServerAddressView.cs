using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.ServerAddress;

/// <summary>
/// The Server address block (doc 27, Connection and sync, "Server address"): a server address and key-hash pin, Save and Clear. The
/// settings pane shows it on the desktop heads and the Android head shows it on the sign-in screen, where it is needed first.
/// </summary>
public static class ServerAddressView
{
    private const string _errorTextToken = "Bazaar.brush.color.text.danger";

    /// <summary>The device-local Server address block: where this client connects. It works with no server connected.</summary>
    /// <param name="address">The editor the block drives.</param>
    public static StackPanel Create(ServerAddressEditor address)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "Server address", FontWeight = FontWeight.SemiBold, FontSize = 16 });
        panel.Children.Add(Secondary("Where this client connects. https needs the server's key-hash pin; plain http works only on this machine. It applies the next time the client starts."));
        if (address.OverrideNote is { } overridden)
        {
            panel.Children.Add(Secondary(overridden));
        }

        var url = new TextBox { PlaceholderText = "https://server.example/", Text = address.Url };
        AutomationProperties.SetName(url, "Server address");
        var pin = new TextBox { PlaceholderText = "Key-hash pin (https only)", Text = address.Pin };
        AutomationProperties.SetName(pin, "Server key-hash pin");
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = address.Error is not null, Text = address.Error };
        if (TryBrush(_errorTextToken) is { } errorBrush)
        {
            error.Foreground = errorBrush;
        }

        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = address.Status is not null, Text = address.Status };
        var save = new Button { Content = "Save address" };
        AutomationProperties.SetName(save, "Save server address");
        var clear = new Button { Content = "Clear" };
        AutomationProperties.SetName(clear, "Clear server address");

        void Sync()
        {
            error.Text = address.Error;
            error.IsVisible = address.Error is not null;
            note.Text = address.Status;
            note.IsVisible = address.Status is not null;
            url.Text = address.Url;
            pin.Text = address.Pin;
        }

        save.Click += (_, _) =>
        {
            address.Url = url.Text ?? string.Empty;
            address.Pin = pin.Text ?? string.Empty;
            address.Save();
            Sync();
        };
        clear.Click += (_, _) =>
        {
            address.Clear();
            Sync();
        };

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(save);
        line.Children.Add(clear);
        panel.Children.Add(url);
        panel.Children.Add(pin);
        panel.Children.Add(line);
        panel.Children.Add(error);
        panel.Children.Add(note);
        return panel;
    }

    private static TextBlock Secondary(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };

    private static IBrush? TryBrush(string key) =>
        Avalonia.Application.Current is { } app && app.TryFindResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush ? brush : null;
}
