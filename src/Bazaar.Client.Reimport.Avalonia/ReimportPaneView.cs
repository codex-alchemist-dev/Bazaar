using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.DiffViewer;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Reimport;

/// <summary>
/// The Re-import pane body (docs/design/76 section 7): the open sessions, or one session's conflicts in the shared diff component. A field
/// in conflict shows base, theirs and ours; a decided field shows one value. Every action is per field. A group of related conflicts gets
/// one confirmation button that names exactly the fields on screen.
/// </summary>
public static class ReimportPaneView
{
    public static Control Create(ReimportPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            var top = new WrapPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(Action("Refresh", "RefreshButton", "Refresh re-imports", () => pane.RefreshAsync()));
            if (pane.Current is not null)
            {
                top.Children.Add(Action("Back to the list", "CloseButton", "Close this session; it waits on the server", () =>
                {
                    pane.Close();
                    return Task.CompletedTask;
                }));
            }

            content.Children.Add(top);
            content.Children.Add(Text(pane.StatusText, "ReimportStatus"));
            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "ReimportNote", secondary: true));
            }

            if (pane.State != ReimportPaneState.Available)
            {
                return;
            }

            if (pane.Current is { } view)
            {
                content.Children.Add(Session(pane, view));
            }
            else
            {
                content.Children.Add(Sessions(pane));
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
        root.AttachedToVisualTree += async (_, _) =>
        {
            pane.Changed += OnChanged;
            if (pane.State == ReimportPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static TextBlock Text(string text, string name, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (secondary)
        {
            ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.secondary");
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

    private static StackPanel Sessions(ReimportPaneViewModel pane)
    {
        var list = Spaced(new StackPanel { Name = "SessionList" }, "space.sm");
        foreach (var s in pane.Sessions)
        {
            var row = Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
            row.Children.Add(new TextBlock { Text = $"{s.Label}: {s.Progress}", VerticalAlignment = VerticalAlignment.Center, Name = "SessionLine" });
            row.Children.Add(Action("Review", $"Open_{s.SessionId:N}", $"Review {s.Label}", () => pane.OpenAsync(s.SessionId)));
            list.Children.Add(row);
        }

        return list;
    }

    private static StackPanel Session(ReimportPaneViewModel pane, SessionView view)
    {
        var box = Spaced(new StackPanel { Name = "SessionView" }, "space.sm");
        box.Children.Add(Text($"{view.Session.Label}: {view.Session.Progress}. {view.Session.FieldsApplied} other fields were applied without a conflict.", "SessionProgress"));

        var groups = pane.Groups;
        var grouped = new HashSet<Guid>();
        foreach (var (key, members) in groups.Where(g => g.Value.Count > 1))
        {
            box.Children.Add(Group(pane, key, members));
            grouped.UnionWith(members.Select(m => m.ConflictId));
        }

        var single = view.Conflicts.Where(c => !grouped.Contains(c.ConflictId)).ToList();
        if (single.Count > 0)
        {
            box.Children.Add(DiffViewerView.Create(single.Select(c => RowFor(pane, c)).ToList()));
        }

        var commit = Action("Commit", "CommitButton", "Commit the re-import", () => pane.CommitAsync(), pane.CanCommit);
        commit.Classes.Add("primary");
        box.Children.Add(commit);
        return box;
    }

    private static StackPanel Group(ReimportPaneViewModel pane, string key, IReadOnlyList<ConflictItem> members)
    {
        var box = Spaced(new StackPanel { Name = $"Group_{key}" }, "space.sm");
        box.Children.Add(new TextBlock { Text = $"Group {key}: {members.Count} related fields", FontWeight = FontWeight.SemiBold });
        box.Children.Add(DiffViewerView.Create(members.Select(c => RowFor(pane, c)).ToList()));
        var confirmation = new GroupConfirmation(key, members.Select(m => m.ConflictId).ToHashSet());
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Action($"Take theirs for these {members.Count}", $"GroupTheirs_{key}", $"Confirm: take theirs for the {members.Count} fields shown in group {key}", () => pane.DecideGroupAsync(confirmation, ConflictChoice.TakeTheirs)));
        buttons.Children.Add(Action($"Keep ours for these {members.Count}", $"GroupOurs_{key}", $"Confirm: keep ours for the {members.Count} fields shown in group {key}", () => pane.DecideGroupAsync(confirmation, ConflictChoice.KeepOurs)));
        box.Children.Add(buttons);
        return box;
    }

    private static DiffRow RowFor(ReimportPaneViewModel pane, ConflictItem c)
    {
        var id = c.ConflictId.ToString("N");
        var field = $"{c.TargetKind} {c.TargetId}: {c.Field}";
        if (!c.NeedsDecision)
        {
            var (value, word) = c.Choice switch
            {
                ConflictChoice.TakeTheirs => (c.Theirs, "Decided: took theirs"),
                ConflictChoice.ManualValue => (c.ManualValue, "Decided: typed value"),
                _ => (c.Ours, "Decided: kept ours"),
            };
            return new DiffRow(id, field, [new DiffCell("Value", value)], [], word);
        }

        return DiffRow.ThreeWay(
            id,
            field,
            c.Base,
            c.Theirs,
            c.Ours,
            [
                new DiffAction("Theirs", "Take theirs", () => pane.DecideAsync(c, ConflictChoice.TakeTheirs)),
                new DiffAction("Ours", "Keep ours", () => pane.DecideAsync(c, ConflictChoice.KeepOurs)),
            ],
            c.State == ConflictState.Stale ? "Stale: ours changed since the diff" : null,
            new DiffManualEntry("Enter a value", v => pane.DecideAsync(c, ConflictChoice.ManualValue, v)));
    }

    private static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }
}
