using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.HardwareProbe;

/// <summary>
/// The Hardware pane body (docs/design/74 section 5.6): the privacy line, the tiers in words, where they came from, the facts grouped
/// by kind, and a re-detect button. Colours come from theme tokens only.
/// </summary>
public static class HardwarePaneView
{
    public static Control Create(HardwarePaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            content.Children.Add(Text(pane.StatusText, "HardwareStatus"));
            if (!pane.IsConnected)
            {
                return;
            }

            content.Children.Add(Text(HardwarePaneViewModel.PrivacyLine, "HardwarePrivacy", secondary: true));
            var redetect = new Button { Content = pane.Probing ? "Detecting" : "Detect again", Name = "RedetectButton", IsEnabled = !pane.Probing };
            AutomationProperties.SetName(redetect, "Detect this device's hardware again");
            redetect.Click += async (_, _) => await pane.RedetectAsync();
            content.Children.Add(redetect);
            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "HardwareNote", secondary: true));
            }

            content.Children.Add(new TextBlock { Text = "Tiers", FontWeight = FontWeight.SemiBold });
            var tiers = new StackPanel { Name = "TierList", Spacing = 2 };
            foreach (var tier in pane.Tiers)
            {
                tiers.Children.Add(Text($"{Title(tier.Axis)}: {Title(tier.Tier)}{(tier.Overridden ? " (set by the operator)" : string.Empty)}", "TierLine"));
            }

            content.Children.Add(tiers);
            content.Children.Add(Text(pane.TierSourceText, "TierSource", secondary: true));

            var facts = new StackPanel { Name = "FactList", Spacing = 2 };
            foreach (var group in pane.Facts.GroupBy(f => f.Kind))
            {
                facts.Children.Add(new TextBlock { Text = Title(group.Key), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
                foreach (var fact in group)
                {
                    facts.Children.Add(Text($"{fact.Attribute.Replace('_', ' ')}: {fact.Value} ({fact.Confidence})", "FactLine"));
                }
            }

            content.Children.Add(facts);
            foreach (var note in pane.Notes)
            {
                content.Children.Add(Text("Probe note: " + note, "ProbeNote", secondary: true));
            }
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Rebuild();
            }
            else
            {
                Dispatcher.UIThread.Post(Rebuild);
            }
        }

        Rebuild();
        root.AttachedToVisualTree += (_, _) => pane.Changed += OnChanged;
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static string Title(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];

    private static TextBlock Text(string text, string name, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        var app = Application.Current;
        if (secondary && app is not null && app.TryGetResource("Bazaar.brush.color.text.secondary", app.ActualThemeVariant, out var value) && value is IBrush brush)
        {
            block.Foreground = brush;
        }

        AutomationProperties.SetName(block, text);
        return block;
    }
}
