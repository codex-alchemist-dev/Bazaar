using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.StatusIncidents;

/// <summary>
/// Theme bindings for the status views. Colours, the mono family and spacing come from theme tokens only and follow a live theme
/// switch; words always show too.
/// </summary>
internal static class StatusVisuals
{
    internal static TextBlock Secondary(TextBlock block) => Colour(block, "color.text.secondary");

    internal static TextBlock Danger(TextBlock block) => Colour(block, "color.text.danger");

    /// <summary>Puts <paramref name="block"/> in the theme's mono family: the exact public text, which is a machine value here.</summary>
    internal static TextBlock Mono(TextBlock block)
    {
        block.Bind(TextBlock.FontFamilyProperty, block.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(block, "font.size.mono", size => block.FontSize = size);
        return block;
    }

    /// <summary>A section heading inside the pane: semibold, with the medium spacing above it so sections read as groups.</summary>
    internal static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold };
        ThemeBinding.BindLength(heading, "space.md", space => heading.Margin = new Thickness(0, space, 0, 0));
        return heading;
    }

    /// <summary>Binds a panel's spacing to a spacing token.</summary>
    internal static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    private static TextBlock Colour(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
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

        var content = StatusVisuals.Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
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
            StatusVisuals.Danger(block);
        }
        else if (secondary)
        {
            StatusVisuals.Secondary(block);
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run, bool enabled = true)
    {
        var button = new Button { Content = text, Name = name, IsEnabled = enabled };
        ThemeBinding.BindLength(button, "space.sm", space => button.Margin = new Thickness(0, 0, space, 0));
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static StackPanel Components(StatusOverview overview)
    {
        var box = StatusVisuals.Spaced(new StackPanel { Name = "ComponentList" }, "space.xs");
        box.Children.Add(StatusVisuals.Heading("Components"));
        foreach (var c in overview.Components)
        {
            var line = $"{c.Name}: {StatusWords.State(c.State)}{(c.Reason is { Length: > 0 } r ? " (" + r + ")" : string.Empty)}{(c.Overridden ? " (set by hand)" : string.Empty)}";
            box.Children.Add(Text(line, "ComponentLine", danger: c.State is ComponentStateKind.Outage));
        }

        return box;
    }

    private static StackPanel Drafts(StatusIncidentsPaneViewModel pane)
    {
        var box = StatusVisuals.Spaced(new StackPanel { Name = "DraftList" }, "space.xs");
        box.Children.Add(StatusVisuals.Heading("Open drafts"));
        if (pane.Overview!.Drafts.Count == 0)
        {
            box.Children.Add(Text("No drafts.", "NoDrafts", secondary: true));
        }

        foreach (var draft in pane.Overview.Drafts)
        {
            var origin = StatusWords.Origin(draft.Origin);
            var row = StatusVisuals.Spaced(new StackPanel { Name = $"Draft_{draft.Id:N}" }, "space.xs");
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
        var box = StatusVisuals.Spaced(new StackPanel { Name = "DraftEditor" }, "space.sm");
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
            var publish = Action("Publish", "PublishButton", "Publish", () => pane.PublishAsync(), pane.CanPublish);
            publish.Classes.Add("primary");
            buttons.Children.Add(publish);
        }

        box.Children.Add(buttons);

        if (pane.Preview is { } preview)
        {
            box.Children.Add(StatusVisuals.Heading("Exact public page"));
            box.Children.Add(StatusVisuals.Mono(new TextBlock { Text = preview.PublicText, TextWrapping = TextWrapping.Wrap, Name = "PreviewText" }));
            box.Children.Add(Text($"Generated {preview.GeneratedAt:u}, valid until {preview.ValidUntil:u}.", "PreviewTimes", secondary: true));
            var diff = new StackPanel { Name = "PreviewDiff" };
            foreach (var line in preview.Diff)
            {
                var word = line.Kind switch { '+' => "Added: ", '-' => "Removed: ", _ => "Same: " };
                diff.Children.Add(StatusVisuals.Mono(new TextBlock { Text = word + line.Text, TextWrapping = TextWrapping.Wrap }));
            }

            box.Children.Add(StatusVisuals.Heading("Change from the last snapshot"));
            box.Children.Add(diff);
        }

        return box;
    }

    private static StackPanel Sinks(StatusIncidentsPaneViewModel pane)
    {
        var box = StatusVisuals.Spaced(new StackPanel { Name = "SinkList" }, "space.xs");
        box.Children.Add(StatusVisuals.Heading("Where the page is published"));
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
        var box = StatusVisuals.Spaced(new StackPanel { Name = "MaintenanceList" }, "space.xs");
        box.Children.Add(StatusVisuals.Heading("Scheduled maintenance"));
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
