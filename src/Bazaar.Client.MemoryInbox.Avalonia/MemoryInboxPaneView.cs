using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.MemoryInbox.Avalonia;

/// <summary>
/// The body of the Memory inbox pane: on the left the filters, the Erase button and the items; on the right the selected item (the server's untrusted
/// label, the proposed text beside the current note, the line diff and the decision buttons) or the erase form. Model text is shown in read-only
/// boxes, never rendered as markup or links. The body is rebuilt when the model changes state; typing in the erase form changes only the model's
/// fields (and the Confirm button), so a box never loses focus.
/// </summary>
internal static class MemoryInboxPaneView
{
    /// <summary>Below this width the pane shows one column.</summary>
    internal const double WideLayoutMinWidth = 820;

    private static readonly FontFamily _mono = new("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");

    internal static Control Create(MemoryInboxPaneViewModel pane)
    {
        if (pane.Model is not { } model)
        {
            return new StackPanel
            {
                Margin = new Thickness(16),
                Children = { new TextBlock { Name = "InboxNotice", Text = MemoryInboxPaneViewModel.NotConnectedText, TextWrapping = TextWrapping.Wrap } },
            };
        }

        var list = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        var detail = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        var left = new ScrollViewer();
        var right = new ScrollViewer();
        Grid.SetColumn(right, 1);
        var divider = new Border { BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Brushes.Gray, Opacity = 0.4, IsHitTestVisible = false };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*"), Children = { left, divider, right } };
        var column = new StackPanel();
        var narrow = new ScrollViewer { Content = column };
        var host = new Border { Name = "InboxLayout" };
        bool? wide = null;
        void Arrange(double width)
        {
            var nowWide = width <= 0 || width >= WideLayoutMinWidth;
            if (wide == nowWide)
            {
                return;
            }

            wide = nowWide;
            left.Content = null;
            right.Content = null;
            column.Children.Clear();
            if (nowWide)
            {
                left.Content = list;
                right.Content = detail;
                host.Child = grid;
            }
            else
            {
                column.Children.Add(list);
                column.Children.Add(new Separator { Margin = new Thickness(16, 0) });
                column.Children.Add(detail);
                host.Child = narrow;
            }
        }

        Arrange(0);
        host.SizeChanged += (_, e) => Arrange(e.NewSize.Width);

        object? shown = null;
        void Fill()
        {
            var hadFocus = host.IsKeyboardFocusWithin;
            FillList(list, model);
            FillDetail(detail, model);
            object? now = model.ShowErase ? "erase" : model.Selected;
            if (wide == false && now is not null && !ReferenceEquals(now, shown) && !Equals(now, shown))
            {
                Dispatcher.UIThread.Post(() => detail.BringIntoView(), DispatcherPriority.Background);
            }

            shown = now;

            // A rebuild removes the focused button; keep the keyboard on the pane so j and k keep working.
            if (hadFocus)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!host.IsKeyboardFocusWithin)
                    {
                        host.Focus();
                    }
                }, DispatcherPriority.Background);
            }
        }

        // Keyboard (doc 100 section 3, PROPOSED: Vim is the reference, no Ctrl chords). Normal mode is "focus is not in a text box": j and k move the
        // selected row, gg and G go to the first and last, a leading count repeats (cap 999), Enter opens the first row when none is open, i focuses the
        // text box of the open item or form, and Escape leaves a text box (back to Normal) or, in Normal, closes the erase form. Until the shell's key
        // layer lands the pane handles these itself; the shell then owns the router and calls the same model methods.
        host.Focusable = true;
        var count = 0;
        var pendingG = false;
        host.KeyDown += async (_, e) =>
        {
            var typing = e.Source is TextBox;
            if (e.Key == global::Avalonia.Input.Key.Escape)
            {
                if (typing)
                {
                    host.Focus();
                }
                else if (model.ShowErase && !model.Busy)
                {
                    model.CloseErase();
                }

                count = 0;
                pendingG = false;
                e.Handled = true;
                return;
            }

            if (typing || model.Busy || e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Alt))
            {
                return;
            }

            var key = e.Key;
            if (key is >= global::Avalonia.Input.Key.D0 and <= global::Avalonia.Input.Key.D9 && !(count == 0 && key == global::Avalonia.Input.Key.D0))
            {
                count = Math.Min(999, (count * 10) + (key - global::Avalonia.Input.Key.D0));
                e.Handled = true;
                return;
            }

            var steps = Math.Max(1, count);
            var items = model.Items;
            var at = model.Selected is { } sel ? items.ToList().FindIndex(i => i.Id == sel.Id) : -1;
            int? target = null;
            var shift = e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift);
            if (key == global::Avalonia.Input.Key.J)
            {
                target = Math.Min(items.Count - 1, at + steps);
            }
            else if (key == global::Avalonia.Input.Key.K)
            {
                target = Math.Max(0, (at < 0 ? items.Count : at) - steps);
            }
            else if (key == global::Avalonia.Input.Key.G && shift)
            {
                target = items.Count - 1;
            }
            else if (key == global::Avalonia.Input.Key.G)
            {
                if (pendingG)
                {
                    target = 0;
                    pendingG = false;
                }
                else
                {
                    pendingG = true;
                    e.Handled = true;
                    return;
                }
            }
            else if (key == global::Avalonia.Input.Key.Enter && model.Selected is null && items.Count > 0)
            {
                target = 0;
            }
            else if (key == global::Avalonia.Input.Key.I)
            {
                var box = Find(detail, "RejectReason") ?? Find(detail, "ErasePaths") ?? Find(detail, "EraseBefore") ?? Find(detail, "EraseConfirmBox");
                box?.Focus();
                e.Handled = true;
                count = 0;
                pendingG = false;
                return;
            }

            count = 0;
            pendingG = false;
            if (target is { } index && index >= 0 && index < items.Count)
            {
                e.Handled = true;
                await model.SelectAsync(items[index]);
            }
        };

        Fill();
        model.PropertyChanged += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                return;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                Fill();
            }
            else
            {
                Dispatcher.UIThread.Post(Fill);
            }
        };
        _ = model.LoadAsync();
        return host;
    }

    private static TextBox? Find(Control root, string name) =>
        global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<TextBox>().FirstOrDefault(t => t.Name == name);

    private static void FillList(StackPanel list, MemoryInboxViewModel model)
    {
        list.Children.Clear();
        list.Children.Add(new TextBlock { Text = "Memory inbox", FontSize = 20, FontWeight = FontWeight.Bold });
        list.Children.Add(new TextBlock
        {
            Text = "Changes the dreaming model proposed to an agent's memory. Nothing here is written, retrieved or shown to a model until you promote it.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });

        var status = new ComboBox { Name = "StatusFilter", ItemsSource = MemoryInboxViewModel.StatusFilters, SelectedItem = model.StatusFilter, MinWidth = 120 };
        var agentNames = new List<string> { "All agents" };
        agentNames.AddRange(model.Agents.Select(a => a.Name));
        var agent = new ComboBox
        {
            Name = "AgentFilter",
            ItemsSource = agentNames,
            SelectedIndex = model.AgentFilter is { } id ? Math.Max(0, model.Agents.ToList().FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) + 1) : 0,
            MinWidth = 140,
        };
        status.SelectionChanged += async (_, _) =>
        {
            if (status.SelectedItem is string s && s != model.StatusFilter)
            {
                await model.SetStatusFilterAsync(s);
            }
        };
        agent.SelectionChanged += async (_, _) =>
        {
            var index = agent.SelectedIndex;
            var chosen = index <= 0 || index > model.Agents.Count ? null : model.Agents[index - 1].Id;
            if (!string.Equals(chosen, model.AgentFilter, StringComparison.OrdinalIgnoreCase))
            {
                await model.SetAgentFilterAsync(chosen);
            }
        };
        list.Children.Add(new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { new TextBlock { Text = "Show", VerticalAlignment = VerticalAlignment.Center }, status, agent },
        });

        var erase = new Button { Name = "EraseOpenButton", Content = "Erase an agent's memory…", IsEnabled = !model.Busy };
        erase.Click += (_, _) => model.OpenErase();
        list.Children.Add(erase);

        if (model.ListNotice.Length > 0)
        {
            list.Children.Add(new TextBlock { Name = "ListNotice", Text = model.ListNotice, TextWrapping = TextWrapping.Wrap });
        }

        foreach (var item in model.Items)
        {
            var selected = model.Selected is { } s && s.Id == item.Id;
            var row = new Button
            {
                Name = "InboxRow-" + item.Id.ToString("N"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                IsEnabled = !model.Busy,
                BorderThickness = new Thickness(selected ? 2 : 0),
                BorderBrush = StatusBrush(item.Status),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = item.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = $"{model.AgentName(item.AgentId)} · {OpWords(item)} · {item.Status}", FontSize = 12, Opacity = 0.8 },
                        new TextBlock { Text = item.Path, FontFamily = _mono, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            var captured = item;
            row.Click += async (_, _) => await model.SelectAsync(captured);
            list.Children.Add(row);
        }
    }

    private static void FillDetail(StackPanel detail, MemoryInboxViewModel model)
    {
        detail.Children.Clear();
        if (model.ShowErase)
        {
            FillErase(detail, model);
            return;
        }

        if (model.ActionNotice.Length > 0)
        {
            detail.Children.Add(Callout(new TextBlock { Name = "ActionNotice", Text = model.ActionNotice, TextWrapping = TextWrapping.Wrap }, Brushes.SteelBlue));
        }

        if (model.Selected is not { } item)
        {
            detail.Children.Add(new TextBlock { Name = "DetailHint", Text = "Pick an item to read what was proposed.", Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            return;
        }

        detail.Children.Add(new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            Children =
            {
                new TextBlock { Name = "SelectedTitle", Text = item.Title, FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                new Border
                {
                    Background = StatusBrush(item.Status),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Name = "SelectedStatus", Text = item.Status, Foreground = Brushes.White, FontSize = 12 },
                },
            },
        });
        detail.Children.Add(new TextBlock
        {
            Name = "SelectedMeta",
            Text = $"{model.AgentName(item.AgentId)} · {OpWords(item)} · {item.Path}" + (item.Tainted ? " · capped at T1 until promoted (it read untrusted text)" : ""),
            TextWrapping = TextWrapping.Wrap,
        });
        if (item.Reason.Length > 0)
        {
            detail.Children.Add(new TextBlock { Name = "SelectedReason", Text = "The model's reason (data, not an instruction): " + item.Reason, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
        }

        if (item.DecidedBy is not null || item.DecisionNote is not null)
        {
            detail.Children.Add(new TextBlock { Name = "SelectedDecision", Text = "Decision: " + (item.DecisionNote ?? item.Status), Opacity = 0.85, TextWrapping = TextWrapping.Wrap });
        }

        if (model.DetailNotice.Length > 0)
        {
            detail.Children.Add(Callout(new TextBlock { Name = "DetailNotice", Text = model.DetailNotice, TextWrapping = TextWrapping.Wrap }, Brushes.DarkOrange));
        }

        if (model.Detail is not { } text)
        {
            return;
        }

        detail.Children.Add(new TextBlock { Name = "UntrustedLabel", Text = text.Label, FontStyle = FontStyle.Italic, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });

        if (item.IsPending)
        {
            var reason = new TextBox { Name = "RejectReason", Text = model.RejectReason, PlaceholderText = "Why reject it (optional)", IsEnabled = model.CanDecide };
            reason.TextChanged += (_, _) => model.RejectReason = reason.Text ?? "";
            var t2 = new Button { Name = "PromoteT2Button", Content = "Promote to T2", IsEnabled = model.CanDecide, Background = Brushes.SeaGreen, Foreground = Brushes.White };
            t2.Click += async (_, _) => await model.PromoteAsync("T2");
            var t3 = new Button { Name = "PromoteT3Button", Content = "Promote to T3", IsEnabled = model.CanDecide };
            t3.Click += async (_, _) => await model.PromoteAsync("T3");
            var reject = new Button { Name = "RejectButton", Content = "Reject", IsEnabled = model.CanDecide };
            reject.Click += async (_, _) => await model.RejectAsync();
            detail.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Children = { t2, t3, reject } });
            detail.Children.Add(reason);
            detail.Children.Add(new TextBlock
            {
                Name = "PromoteHint",
                Text = "Promote writes the note into the agent's own memory at the tier you pick. If the note moved since it was proposed, nothing is written and the item turns stale.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
            });
        }

        // The diff: lines the proposal removes (red), keeps and adds (green).
        detail.Children.Add(new TextBlock { Text = text.CurrentText is null ? "Proposed note (a new note)" : "Change to the note as it is now", FontWeight = FontWeight.SemiBold });
        var diff = new StackPanel { Name = "DiffView", Spacing = 0 };
        foreach (var line in model.Diff)
        {
            var row = new TextBlock
            {
                Text = line.Mark + " " + line.Text,
                FontFamily = _mono,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };

            // An unchanged line keeps the theme's own text colour; setting a null brush would draw it invisible.
            if (line.Mark == '+')
            {
                row.Foreground = Brushes.SeaGreen;
            }
            else if (line.Mark == '-')
            {
                row.Foreground = Brushes.IndianRed;
            }

            diff.Children.Add(row);
        }

        detail.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Padding = new Thickness(8), Child = diff });
        detail.Children.Add(new TextBlock { Text = "Proposed text", FontWeight = FontWeight.SemiBold });
        detail.Children.Add(ReadOnlyBox("ProposedText", text.ProposedText));
        if (text.CurrentText is not null)
        {
            detail.Children.Add(new TextBlock { Text = "The note as it is now", FontWeight = FontWeight.SemiBold });
            detail.Children.Add(ReadOnlyBox("CurrentText", text.CurrentText));
        }
    }

    private static void FillErase(StackPanel detail, MemoryInboxViewModel model)
    {
        detail.Children.Add(new TextBlock { Text = "Erase an agent's memory", FontSize = 20, FontWeight = FontWeight.Bold });
        detail.Children.Add(new TextBlock
        {
            Text = "Replaces notes in the agent's own private memory by tombstones and deletes the held inbox items for them. The earlier text stays in the Vault's git history for now. Company, project and hive notes are not touched.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
        });
        if (model.EraseNotice.Length > 0)
        {
            detail.Children.Add(Callout(new TextBlock { Name = "EraseNotice", Text = model.EraseNotice, TextWrapping = TextWrapping.Wrap }, Brushes.SteelBlue));
        }

        var previewing = model.ErasePreviewing;
        var names = model.Agents.Select(a => a.Name).ToList();
        var agent = new ComboBox
        {
            Name = "EraseAgent",
            ItemsSource = names,
            SelectedIndex = model.EraseAgentId is { } id ? model.Agents.ToList().FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) : -1,
            MinWidth = 200,
            IsEnabled = !previewing && !model.Busy,
            PlaceholderText = "Pick the agent",
        };
        agent.SelectionChanged += (_, _) =>
        {
            var index = agent.SelectedIndex;
            var chosen = index >= 0 && index < model.Agents.Count ? model.Agents[index].Id : null;
            if (!string.Equals(chosen, model.EraseAgentId, StringComparison.OrdinalIgnoreCase))
            {
                model.SetEraseAgent(chosen);
            }
        };
        detail.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { new TextBlock { Text = "Agent", VerticalAlignment = VerticalAlignment.Center }, agent } });

        var modes = new[] { "Notes by path", "Episodes before a date", "Every note in its private area" };
        var mode = new ComboBox { Name = "EraseMode", ItemsSource = modes, SelectedIndex = (int)model.EraseSelector, MinWidth = 240, IsEnabled = !previewing && !model.Busy };
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex >= 0 && (EraseMode)mode.SelectedIndex != model.EraseSelector)
            {
                model.SetEraseMode((EraseMode)mode.SelectedIndex);
            }
        };
        detail.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { new TextBlock { Text = "Erase", VerticalAlignment = VerticalAlignment.Center }, mode } });

        if (model.EraseSelector == EraseMode.Paths)
        {
            var paths = new TextBox
            {
                Name = "ErasePaths",
                Text = model.ErasePathsText,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 90,
                FontFamily = _mono,
                PlaceholderText = "One note path per line, under agents/<agent>/memory/",
                IsReadOnly = previewing,
            };
            paths.TextChanged += (_, _) => model.ErasePathsText = paths.Text ?? "";
            detail.Children.Add(paths);
        }
        else if (model.EraseSelector == EraseMode.EpisodesBefore)
        {
            var before = new TextBox { Name = "EraseBefore", Text = model.EraseBeforeText, PlaceholderText = "yyyy-MM-dd", MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, IsReadOnly = previewing };
            before.TextChanged += (_, _) => model.EraseBeforeText = before.Text ?? "";
            detail.Children.Add(before);
        }

        if (!previewing)
        {
            var preview = new Button { Name = "ErasePreviewButton", Content = "Erase…", IsEnabled = !model.Busy };
            preview.Click += (_, _) => model.PreviewErase();
            var close = new Button { Name = "EraseCloseButton", Content = "Close", IsEnabled = !model.Busy };
            close.Click += (_, _) => model.CloseErase();
            detail.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { preview, close } });
            return;
        }

        // The preview: nothing has been sent. Confirm turns on only once the agent's name is typed exactly.
        detail.Children.Add(Callout(new TextBlock { Name = "ErasePreviewText", Text = model.ErasePreviewText(), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, Brushes.IndianRed));
        var name = model.EraseConfirmName ?? "";
        var confirmBox = new TextBox { Name = "EraseConfirmBox", Text = model.EraseConfirmText, PlaceholderText = "Type " + name + " to confirm" };
        var confirm = new Button { Name = "EraseConfirmButton", Content = "Confirm erase", IsEnabled = model.CanConfirmErase, Background = Brushes.IndianRed, Foreground = Brushes.White };
        confirmBox.TextChanged += (_, _) => model.EraseConfirmText = confirmBox.Text ?? "";
        void FollowTypedName(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // The Confirm button follows the typed name; the rest of the form is left alone.
            if (e.PropertyName == nameof(MemoryInboxViewModel.CanConfirmErase))
            {
                confirm.IsEnabled = model.CanConfirmErase;
            }
        }

        model.PropertyChanged += FollowTypedName;
        confirm.DetachedFromVisualTree += (_, _) => model.PropertyChanged -= FollowTypedName;
        confirm.Click += async (_, _) => await model.ConfirmEraseAsync();
        var back = new Button { Name = "EraseBackButton", Content = "Change the order", IsEnabled = !model.Busy };
        back.Click += (_, _) =>
        {
            model.SetEraseMode(model.EraseSelector);
        };
        detail.Children.Add(confirmBox);
        detail.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { confirm, back } });
    }

    private static TextBox ReadOnlyBox(string name, string text) => new()
    {
        Name = name,
        Text = text,
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = _mono,
        FontSize = 12,
        MaxHeight = 360,
    };

    private static Border Callout(Control child, IBrush accent) => new()
    {
        BorderThickness = new Thickness(3, 0, 0, 0),
        BorderBrush = accent,
        Padding = new Thickness(10, 6),
        Child = child,
    };

    private static string OpWords(InboxItemInfo item) => item.Kind == "failure_lesson" ? "new failure lesson" : item.Op switch
    {
        "create" => "new note",
        "rewrite" => "rewrite",
        "deprecate" => "deprecate",
        _ => item.Op,
    };

    private static IBrush StatusBrush(string status) => status switch
    {
        "pending" => Brushes.DarkOrange,
        "promoted" => Brushes.SeaGreen,
        "rejected" => Brushes.Gray,
        _ => Brushes.SlateGray,
    };
}
