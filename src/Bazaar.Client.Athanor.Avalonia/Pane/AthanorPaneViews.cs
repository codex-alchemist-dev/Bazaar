using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Athanor.Pane;

/// <summary>
/// The pane body of the Athanor editor. The pane module registers it with the pane registry. The chrome (tabs, banners, buttons) takes
/// its colours and spacing from theme tokens; the editor surface colours itself through Athanor's own theme sync.
/// </summary>
internal static class AthanorPaneViews
{
    internal static Control Editor(AthanorPaneViewModel pane)
    {
        if (pane.IsEmpty)
        {
            return ThemeVisuals.Muted(AthanorPaneViewModel.EmptyMessage);
        }

        var tabs = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => Stack(Orientation.Horizontal)),
            ItemTemplate = new FuncDataTemplate<AthanorTabItem>((tab, _) => TabButton(pane, tab)),
        };
        AutomationProperties.SetName(tabs, "Open documents");

        var banner = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(banner, TextBlock.ForegroundProperty, "color.text.danger");
        var keepMine = new Button { Content = "Keep mine", HorizontalAlignment = HorizontalAlignment.Left };
        keepMine.Click += (_, _) => _ = pane.KeepMineAsync();
        var draftText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var restore = new Button { Content = "Restore", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(restore, "Restore draft");
        restore.Click += (_, _) => _ = pane.RestoreDraftAsync();
        var discard = new Button { Content = "Discard", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(discard, "Discard draft");
        discard.Click += (_, _) => _ = pane.DiscardDraftAsync();
        var draftBanner = Stack(Orientation.Vertical);
        draftBanner.Children.AddRange([draftText, restore, discard]);
        var save = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Left, Classes = { "primary" } };
        AutomationProperties.SetName(save, "Save document");
        save.Click += (_, _) => _ = pane.SaveActiveAsync();

        Control? surface = pane.Host as Control ?? (pane.Host as Bazaar.Client.Athanor.Hosting.IEditorSurfaceHost)?.Surface;
        var editor = new TextBox { AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetName(editor, "Document text");

        var updating = false;
        editor.TextChanged += (_, _) =>
        {
            if (!updating)
            {
                pane.EditActive(editor.Text ?? string.Empty);
            }
        };

        void Render()
        {
            updating = true;
            try
            {
                tabs.ItemsSource = pane.Tabs;
                var active = pane.ActiveTab;
                editor.IsVisible = surface is null && active is not null;
                editor.IsReadOnly = active?.ReadOnly ?? true;
                if (!string.Equals(editor.Text ?? string.Empty, pane.ActiveContent, StringComparison.Ordinal))
                {
                    editor.Text = pane.ActiveContent;
                }

                save.IsEnabled = active is { Dirty: true };
                var conflict = pane.ActiveConflict;
                banner.IsVisible = conflict is not null || pane.ActiveUnavailableReason is not null;
                banner.Text = conflict is not null
                    ? "The server has a newer revision of this document."
                    : pane.ActiveUnavailableReason is { } reason ? "Not saved: " + reason : string.Empty;
                keepMine.IsVisible = conflict is not null;
                var draft = pane.PendingDraft;
                draftBanner.IsVisible = draft is not null;
                draftText.Text = draft is null ? string.Empty : $"An unsaved draft from {draft.SavedAt.LocalDateTime:g} was found.";
            }
            finally
            {
                updating = false;
            }
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Render();
            }
            else
            {
                Dispatcher.UIThread.Post(Render);
            }
        }

        var root = new DockPanel { LastChildFill = true };
        var header = Stack(Orientation.Vertical);
        header.Children.AddRange([tabs, draftBanner, save, banner, keepMine]);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(surface ?? editor);

        root.AttachedToVisualTree += (_, _) =>
        {
            pane.Changed += OnChanged;
            Render();
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        Render();
        return root;
    }

    // The chrome's rows and columns sit the extra-small space apart.
    private static StackPanel Stack(Orientation orientation)
    {
        var stack = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(stack, "space.xs", space => stack.Spacing = space);
        return stack;
    }

    private static Button TabButton(AthanorPaneViewModel pane, AthanorTabItem? tab)
    {
        var button = new Button
        {
            Content = tab?.Label ?? string.Empty,
            FontWeight = tab is { Active: true } ? FontWeight.SemiBold : FontWeight.Normal,
        };
        if (tab is not null)
        {
            AutomationProperties.SetName(button, tab.Label);
            button.Click += (_, _) => pane.Activate(tab.Id);
        }

        return button;
    }
}
