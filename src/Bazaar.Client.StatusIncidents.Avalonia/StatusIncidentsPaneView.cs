using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.StatusIncidents;

/// <summary>Theme lookups for the status views. Colours come from theme tokens only; words always show too.</summary>
internal static class StatusBrushes
{
    internal static IBrush Border() => First("Bazaar.brush.color.border.default");

    internal static IBrush Secondary() => First("Bazaar.brush.color.text.secondary");

    internal static IBrush Danger() => First("Bazaar.brush.color.text.danger", "Bazaar.brush.color.text.secondary");

    private static IBrush First(params string[] keys)
    {
        var app = Application.Current;
        if (app is null)
        {
            return Brushes.Transparent;
        }

        foreach (var key in keys)
        {
            if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush)
            {
                return brush;
            }
        }

        return Brushes.Transparent;
    }
}

/// <summary>
/// The Status incidents pane body (docs/design/77 section 11.2): components, drafts, the editor with live linter messages, the exact
/// public preview with its diff, sink freshness, maintenance and publish. All text is plain text.
/// </summary>
public static class StatusIncidentsPaneView
{
    public static Control Create(StatusIncidentsPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            content.Children.Add(Action("Refresh", "RefreshButton", "Refresh status", () => pane.RefreshAsync()));
            content.Children.Add(Text(pane.StatusText, "StatusLine"));
            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "StatusNote", secondary: true));
            }

            if (pane.State is not (StatusPaneState.Available or StatusPaneState.Unreachable) || pane.Overview is null)
            {
                return;
            }

            if (pane.PublishView)
            {
                content.Children.Add(Editor(pane));
                content.Children.Add(Drafts(pane));
            }
            else
            {
                content.Children.Add(Components(pane.Overview));
                content.Children.Add(Drafts(pane));
                content.Children.Add(Editor(pane));
            }

            content.Children.Add(Sinks(pane));
            content.Children.Add(Maintenance(pane.Overview));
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
        root.AttachedToVisualTree += async (_, _) =>
        {
            pane.Changed += OnChanged;
            if (pane.State == StatusPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static TextBlock Text(string text, string name, bool secondary = false, bool danger = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (danger)
        {
            block.Foreground = StatusBrushes.Danger();
        }
        else if (secondary)
        {
            block.Foreground = StatusBrushes.Secondary();
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run, bool enabled = true)
    {
        var button = new Button { Content = text, Name = name, Margin = new Thickness(0, 0, 8, 0), IsEnabled = enabled };
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static StackPanel Components(StatusOverview overview)
    {
        var box = new StackPanel { Spacing = 4, Name = "ComponentList" };
        box.Children.Add(new TextBlock { Text = "Components", FontWeight = FontWeight.SemiBold });
        foreach (var c in overview.Components)
        {
            var line = $"{c.Name}: {StatusWords.State(c.State)}{(c.Reason is { Length: > 0 } r ? " (" + r + ")" : string.Empty)}{(c.Overridden ? " (set by hand)" : string.Empty)}";
            box.Children.Add(Text(line, "ComponentLine", danger: c.State is ComponentStateKind.Outage));
        }

        return box;
    }

    private static StackPanel Drafts(StatusIncidentsPaneViewModel pane)
    {
        var box = new StackPanel { Spacing = 4, Name = "DraftList" };
        box.Children.Add(new TextBlock { Text = "Open drafts", FontWeight = FontWeight.SemiBold });
        if (pane.Overview!.Drafts.Count == 0)
        {
            box.Children.Add(Text("No drafts.", "NoDrafts", secondary: true));
        }

        foreach (var draft in pane.Overview.Drafts)
        {
            var origin = StatusWords.Origin(draft.Origin);
            var row = new StackPanel { Spacing = 2, Name = $"Draft_{draft.Id:N}" };
            row.Children.Add(new TextBlock { Text = draft.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(Text("Affects " + (draft.ComponentNames.Count == 0 ? "no component" : string.Join(", ", draft.ComponentNames)), "DraftScope", secondary: true));
            if (origin.Length > 0)
            {
                row.Children.Add(Text(origin, "DraftOrigin", secondary: true));
            }

            row.Children.Add(Action("Edit", $"Edit_{draft.Id:N}", "Edit draft " + draft.Title, () =>
            {
                pane.Select(draft);
                return Task.CompletedTask;
            }));
            box.Children.Add(row);
        }

        return box;
    }

    private static StackPanel Editor(StatusIncidentsPaneViewModel pane)
    {
        var box = new StackPanel { Spacing = 6, Name = "DraftEditor" };
        if (pane.Selected is not { } draft)
        {
            return box;
        }

        box.Children.Add(new TextBlock { Text = "Editing: " + draft.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        var phase = new ComboBox { Name = "PhaseBox", ItemsSource = Enum.GetValues<PhaseKind>().Select(StatusWords.Phase).ToArray(), SelectedIndex = (int)pane.EditorPhase, IsEnabled = pane.Rights.CanDraft };
        AutomationProperties.SetName(phase, "Phase");
        phase.SelectionChanged += (_, _) =>
        {
            if (phase.SelectedIndex >= 0 && (PhaseKind)phase.SelectedIndex != pane.EditorPhase)
            {
                pane.SetPhase((PhaseKind)phase.SelectedIndex);
            }
        };
        box.Children.Add(phase);

        var editor = new TextBox { Name = "EditorBox", Text = pane.EditorText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, IsReadOnly = !pane.Rights.CanDraft };
        AutomationProperties.SetName(editor, "Update text");
        editor.LostFocus += async (_, _) =>
        {
            if (!string.Equals(editor.Text ?? string.Empty, pane.EditorText, StringComparison.Ordinal))
            {
                await pane.EditAsync(editor.Text ?? string.Empty);
            }
        };
        box.Children.Add(editor);

        if (pane.Lint is { } lint)
        {
            if (lint.Passed)
            {
                box.Children.Add(Text("Linter: passed.", "LintPassed"));
            }
            else
            {
                foreach (var rule in lint.Rules)
                {
                    box.Children.Add(Text("Linter blocked: " + rule, "LintRule", danger: true));
                }
            }
        }

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Action("Check", "CheckButton", "Check text with the linter", () => pane.EditAsync(editor.Text ?? string.Empty), pane.Rights.CanDraft));
        buttons.Children.Add(Action("Save", "SaveButton", "Save draft", () => pane.SaveAsync(), pane.Rights.CanDraft && pane.Lint is { Passed: true } && pane.Dirty));
        buttons.Children.Add(Action("Preview", "PreviewButton", "Preview the public page", () => pane.PreviewAsync(), !pane.Dirty));
        if (pane.Rights.CanPublish)
        {
            buttons.Children.Add(Action("Publish", "PublishButton", "Publish", () => pane.PublishAsync(), pane.CanPublish));
        }

        box.Children.Add(buttons);

        if (pane.Preview is { } preview)
        {
            box.Children.Add(new TextBlock { Text = "Exact public page", FontWeight = FontWeight.SemiBold });
            box.Children.Add(new TextBlock { Text = preview.PublicText, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), Name = "PreviewText" });
            box.Children.Add(Text($"Generated {preview.GeneratedAt:u}, valid until {preview.ValidUntil:u}.", "PreviewTimes", secondary: true));
            var diff = new StackPanel { Name = "PreviewDiff" };
            foreach (var line in preview.Diff)
            {
                var word = line.Kind switch { '+' => "Added: ", '-' => "Removed: ", _ => "Same: " };
                diff.Children.Add(new TextBlock { Text = word + line.Text, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
            }

            box.Children.Add(new TextBlock { Text = "Change from the last snapshot", FontWeight = FontWeight.SemiBold });
            box.Children.Add(diff);
        }

        return box;
    }

    private static StackPanel Sinks(StatusIncidentsPaneViewModel pane)
    {
        var box = new StackPanel { Spacing = 4, Name = "SinkList" };
        box.Children.Add(new TextBlock { Text = "Where the page is published", FontWeight = FontWeight.SemiBold });
        if (pane.Overview!.Sinks.Count == 0)
        {
            box.Children.Add(Text("No sink is set up, so nothing is published.", "NoSinks", secondary: true));
        }

        foreach (var sink in pane.Overview.Sinks)
        {
            box.Children.Add(Text(pane.SinkLine(sink), "SinkLine", danger: sink.ConsecutiveFailures > 0));
        }

        return box;
    }

    private static StackPanel Maintenance(StatusOverview overview)
    {
        var box = new StackPanel { Spacing = 4, Name = "MaintenanceList" };
        box.Children.Add(new TextBlock { Text = "Scheduled maintenance", FontWeight = FontWeight.SemiBold });
        if (overview.Maintenance.Count == 0)
        {
            box.Children.Add(Text("None scheduled.", "NoMaintenance", secondary: true));
        }

        foreach (var m in overview.Maintenance)
        {
            box.Children.Add(Text($"{m.Title}: {m.StartsAt:u} to {m.EndsAt:u} ({string.Join(", ", m.ComponentNames)})", "MaintenanceLine"));
        }

        return box;
    }
}
