using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.MemoryInbox.Avalonia;

/// <summary>
/// The body of the Memory inbox pane (docs/design/08-memory-system.md section 7.7) in the doc 100 section 4 and doc 101 section 1.1 design
/// language. On the left: the pane heading with its count, the purpose line, the filters, the Erase button and one 44 px list row per item
/// (the title; what changes and for which agent; the target path in mono; the status as a word in a state pill and the age in words). On
/// the right: the selected item (its title and state, the server's untrusted label, its facts, the decision buttons, the line diff and the
/// proposed text beside the current note) or the erase form. Model text is shown in read-only boxes, never rendered as markup or links.
/// Every colour, size and family comes from theme tokens through the shared blocks. The body is rebuilt when the model changes state;
/// typing in the erase form changes only the model's fields (and the Confirm button), so a box never loses focus.
/// </summary>
internal static class MemoryInboxPaneView
{
    /// <summary>Below this width the pane shows one column (doc 08 section 7.7 item 8: "Below 820 pixels").</summary>
    internal const double WideLayoutMinWidth = 820;

    /// <summary>What the pane is for: the purpose line of its empty and not-connected states.</summary>
    internal const string PurposeText = "Changes the dreaming model proposed to an agent's memory wait here. Nothing is written, retrieved or shown to a model until you promote it.";

    /// <summary>The untrusted label while the server's own is not in hand (the item is loading, or its fetch failed).</summary>
    internal const string UntrustedFallbackText = "Proposed by the dreaming model, untrusted.";

    // The status filters as the person reads them, in the order of MemoryInboxViewModel.StatusFilters.
    private static readonly string[] _statusWords = [.. MemoryInboxViewModel.StatusFilters.Select(StatusWord)];

    internal static Control Create(MemoryInboxPaneViewModel pane)
    {
        if (pane.Model is not { } model)
        {
            var notice = ThemeVisuals.Body(MemoryInboxPaneViewModel.NotConnectedText);
            notice.Name = "InboxNotice";
            var state = new StackPanel { Children = { ThemeVisuals.Heading("Memory inbox"), ThemeVisuals.EmptyState(PurposeText), notice } };
            ThemeBinding.BindLength(state, "space.md", x => state.Spacing = x);
            ThemeBinding.BindLength(state, "space.xl", x => state.Margin = new Thickness(x));
            var empty = new Border { Child = state };
            ThemeBinding.BindBrush(empty, Border.BackgroundProperty, "color.background.surface");
            return empty;
        }

        // The list runs flush to its column so rows fill it edge to edge; the detail gets the pane's reading margins.
        var list = new StackPanel();
        var detail = new StackPanel();
        ThemeBinding.BindLength(detail, "space.lg", x => detail.Spacing = x);
        var detailMargin = new Border { Child = detail };
        ThemeBinding.BindPadding(detailMargin, "space.xl", "space.lg");
        var left = new ScrollViewer();
        var right = new ScrollViewer();
        var divider = new Border { IsHitTestVisible = false };
        ThemeBinding.BindBrush(divider, Border.BackgroundProperty, "color.border.subtle");
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(right, 2);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,1,*"), Children = { left, divider, right } };

        // The list column is a side sheet wide: room for a title, its path and the state pill, and the rest of the pane for the text.
        ThemeBinding.BindLength(grid, "layout.sheet.side.width", x => grid.ColumnDefinitions[0].Width = new GridLength(x));
        var hairline = new Border { Height = 1, IsHitTestVisible = false };
        ThemeBinding.BindBrush(hairline, Border.BackgroundProperty, "color.border.subtle");
        var column = new StackPanel();
        var narrow = new ScrollViewer { Content = column };
        var host = new Border { Name = "InboxLayout" };
        ThemeBinding.BindBrush(host, Border.BackgroundProperty, "color.background.surface");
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
                right.Content = detailMargin;
                host.Child = grid;
            }
            else
            {
                column.Children.Add(list);
                column.Children.Add(hairline);
                column.Children.Add(detailMargin);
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
                Dispatcher.UIThread.Post(() => detailMargin.BringIntoView(), DispatcherPriority.Background);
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

        // The header: the heading with its count as a small figure beside it (doc 101 section 1.1: counts are not tiles), then the purpose.
        var heading = ThemeVisuals.Heading("Memory inbox");
        var count = ThemeVisuals.Caption(model.Items.Count.ToString(CultureInfo.InvariantCulture));
        count.Name = "InboxCount";
        heading.VerticalAlignment = count.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { heading, count } };
        ThemeBinding.BindLength(header, "space.sm", x => header.Spacing = x);
        var top = new StackPanel { Children = { header, Hint(PurposeText) } };
        ThemeBinding.BindLength(top, "space.sm", x => top.Spacing = x);
        list.Children.Add(Padded(top, "space.lg"));

        var status = new ComboBox
        {
            Name = "StatusFilter",
            ItemsSource = _statusWords,
            SelectedIndex = Math.Max(0, MemoryInboxViewModel.StatusFilters.ToList().IndexOf(model.StatusFilter)),
        };
        AutomationProperties.SetName(status, "Which items to show");
        var agentNames = new List<string> { "All agents" };
        agentNames.AddRange(model.Agents.Select(a => a.Name));
        var agent = new ComboBox
        {
            Name = "AgentFilter",
            ItemsSource = agentNames,
            SelectedIndex = model.AgentFilter is { } id ? Math.Max(0, model.Agents.ToList().FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) + 1) : 0,
        };
        AutomationProperties.SetName(agent, "Whose memory to show");
        status.SelectionChanged += async (_, _) =>
        {
            var index = status.SelectedIndex;
            if (index >= 0 && index < MemoryInboxViewModel.StatusFilters.Count && MemoryInboxViewModel.StatusFilters[index] != model.StatusFilter)
            {
                await model.SetStatusFilterAsync(MemoryInboxViewModel.StatusFilters[index]);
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
        var show = ThemeVisuals.Label("Show");
        show.VerticalAlignment = VerticalAlignment.Center;
        var filters = new WrapPanel { Orientation = Orientation.Horizontal, Children = { show, status, agent } };
        ThemeBinding.BindLength(filters, "space.sm", x => filters.ItemSpacing = filters.LineSpacing = x);
        var erase = ThemeVisuals.Secondary(new Button { Name = "EraseOpenButton", Content = "Erase an agent's memory…", IsEnabled = !model.Busy });
        erase.Click += (_, _) => model.OpenErase();
        var tools = new StackPanel { Children = { filters, erase } };
        ThemeBinding.BindLength(tools, "space.md", x => tools.Spacing = x);
        list.Children.Add(Padded(tools, "space.sm"));

        // Nothing listed: the purpose of this filter and what fills it (the model's words); a refusal over a listed page sits in a well.
        if (model.ListNotice.Length > 0)
        {
            if (model.Items.Count == 0)
            {
                var empty = ThemeVisuals.EmptyState(model.ListNotice);
                ((TextBlock)empty.Children[0]).Name = "ListNotice";
                list.Children.Add(Padded(empty, "space.lg"));
            }
            else
            {
                list.Children.Add(Padded(Notice(model.ListNotice, "ListNotice"), "space.sm"));
            }
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var item in model.Items)
        {
            list.Children.Add(Row(model, item, now));
        }
    }

    // One 44 px row (doc 100 section 4, doc 08 section 7.7 item 2): an icon for the kind of change, the title, what changes and for whom,
    // the target path in mono under it, and on the right the status as a word plus colour with the age in words. No joined meta string.
    private static Button Row(MemoryInboxViewModel model, InboxItemInfo item, DateTimeOffset now)
    {
        var pill = ThemeVisuals.StatePill(StatusWord(item.Status), PillFor(item.Status));
        pill.HorizontalAlignment = HorizontalAlignment.Right;
        var age = ThemeVisuals.Caption(ThemeVisuals.RelativeTime(item.CreatedAt, now));
        age.Name = "RowAge";
        age.HorizontalAlignment = HorizontalAlignment.Right;
        var meta = new StackPanel { Children = { pill, age } };
        ThemeBinding.BindLength(meta, "space.xs", x => meta.Spacing = x);
        var row = ThemeVisuals.ListRow(item.Title, ChangeWords(item, model.AgentName(item.AgentId)), Icon(OpIcon(item)), meta);
        var path = MonoCaption(item.Path);
        path.Name = "RowPath";
        ((Panel)row.TitleText.Parent!).Children.Add(path);
        row.IsSelected = model.Selected is { } s && s.Id == item.Id;

        // A flat button around the row, so the row takes keyboard focus and Enter and reads as a button; the row draws hover and selection.
        var button = new Button
        {
            Name = "InboxRow-" + item.Id.ToString("N"),
            Content = row,
            Padding = default,
            BorderThickness = default,
            CornerRadius = default,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsEnabled = !model.Busy,
        };
        button.Classes.Add("subtle");
        foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled" })
        {
            button.Resources[key] = Brushes.Transparent;
        }

        AutomationProperties.SetName(button, $"{item.Title}, {StatusWord(item.Status)}");
        var captured = item;
        button.Click += async (_, _) => await model.SelectAsync(captured);
        return button;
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
            detail.Children.Add(Notice(model.ActionNotice, "ActionNotice"));
        }

        if (model.Selected is not { } item)
        {
            var hint = model.Items.Count > 0
                ? ThemeVisuals.EmptyState("Pick an item to read what was proposed and decide it.", "Enter", "open the first item")
                : ThemeVisuals.EmptyState("The item you pick shows here, beside the note it would change.");
            ((TextBlock)hint.Children[0]).Name = "DetailHint";
            detail.Children.Add(hint);
            return;
        }

        var title = ThemeVisuals.Title(item.Title);
        title.Name = "SelectedTitle";
        title.VerticalAlignment = VerticalAlignment.Center;
        var pill = ThemeVisuals.StatePill(StatusWord(item.Status), PillFor(item.Status));
        ((StackPanel)pill.Child!).Children.OfType<TextBlock>().First().Name = "SelectedStatus";
        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, Children = { title, pill } };
        ThemeBinding.BindLength(titleLine, "space.md", x => titleLine.ItemSpacing = titleLine.LineSpacing = x);
        var head = new StackPanel { Children = { titleLine } };
        ThemeBinding.BindLength(head, "space.sm", x => head.Spacing = x);
        // The label over everything the model wrote (doc 08 section 7.7 item 2): the server's own words once the item is fetched, and the
        // same meaning while it loads or when the fetch failed, so the title and reason above the facts are never shown unmarked.
        var label = Hint(model.Detail is { Label.Length: > 0 } loaded ? loaded.Label : UntrustedFallbackText);
        label.Name = "UntrustedLabel";
        var mark = Icon(IconKind.Alert);
        var labelLine = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, label } };
        ThemeBinding.BindLength(labelLine, "space.sm", x => labelLine.Spacing = x);
        head.Children.Add(labelLine);

        detail.Children.Add(head);
        detail.Children.Add(Facts(model, item));

        if (model.DetailNotice.Length > 0)
        {
            detail.Children.Add(Notice(model.DetailNotice, "DetailNotice"));
        }

        if (model.Detail is not { } text)
        {
            return;
        }

        if (item.IsPending)
        {
            // One primary action: promoting at the default tier. Reject is a quiet danger button; none has a single-key shortcut (item 10).
            var t2 = ThemeVisuals.Primary(new Button { Name = "PromoteT2Button", Content = "Promote to T2", IsEnabled = model.CanDecide });
            t2.Click += async (_, _) => await model.PromoteAsync("T2");
            var t3 = ThemeVisuals.Secondary(new Button { Name = "PromoteT3Button", Content = "Promote to T3", IsEnabled = model.CanDecide });
            t3.Click += async (_, _) => await model.PromoteAsync("T3");
            var reject = ThemeVisuals.Secondary(new Button { Name = "RejectButton", Content = "Reject", IsEnabled = model.CanDecide });
            reject.Classes.Add("danger");
            reject.Click += async (_, _) => await model.RejectAsync();
            var actions = new WrapPanel { Orientation = Orientation.Horizontal, Children = { t2, t3, reject } };
            ThemeBinding.BindLength(actions, "space.sm", x => actions.ItemSpacing = actions.LineSpacing = x);
            var reason = ThemeVisuals.Input(new TextBox { Name = "RejectReason", Text = model.RejectReason, PlaceholderText = "Why reject it (optional)", IsEnabled = model.CanDecide });
            reason.MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize);
            reason.HorizontalAlignment = HorizontalAlignment.Left;
            reason.MinWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize) / 2;
            AutomationProperties.SetName(reason, "Why reject it");
            reason.TextChanged += (_, _) => model.RejectReason = reason.Text ?? "";
            var promoteHint = Hint("Promote writes the note into the agent's own memory at the tier you pick. If the note moved since it was proposed, nothing is written and the item turns stale.");
            promoteHint.Name = "PromoteHint";
            var decide = new StackPanel { Children = { actions, reason, promoteHint } };
            ThemeBinding.BindLength(decide, "space.sm", x => decide.Spacing = x);
            detail.Children.Add(decide);
        }

        // The diff: lines the proposal removes, keeps and adds, each marked by its sign and a health colour, never colour alone.
        var diff = new StackPanel { Name = "DiffView" };
        foreach (var line in model.Diff)
        {
            diff.Children.Add(DiffRow(line));
        }

        detail.Children.Add(Section(text.CurrentText is null ? "The proposed note, which is new" : "Changes to the note as it is now", ThemeVisuals.Well(diff)));
        detail.Children.Add(Section("Proposed text", ReadOnlyBox("ProposedText", text.ProposedText)));
        if (text.CurrentText is not null)
        {
            detail.Children.Add(Section("The note as it is now", ReadOnlyBox("CurrentText", text.CurrentText)));
        }
    }

    // The item's facts in their own positions (doc 101 section 1.1): label on the left in secondary text, the value on the right.
    private static Grid Facts(MemoryInboxViewModel model, InboxItemInfo item)
    {
        var path = ThemeVisuals.Mono(item.Path);
        path.Name = "SelectedPath";
        var facts = new List<(string, Control)>
        {
            ("Agent", ThemeVisuals.Body(model.AgentName(item.AgentId))),
            ("Change", ThemeVisuals.Body(Sentence(OpWords(item)))),
            ("Note", path),
            ("Proposed", ThemeVisuals.Body(Sentence(ThemeVisuals.RelativeTime(item.CreatedAt, DateTimeOffset.UtcNow)))),
        };
        if (item.Tainted)
        {
            var taint = ThemeVisuals.Body("Capped at T1 until promoted, because it read untrusted text.");
            taint.Name = "SelectedTaint";
            facts.Add(("Trust", taint));
        }

        if (item.Reason.Length > 0)
        {
            var reason = ThemeVisuals.Body(item.Reason);
            reason.Name = "SelectedReason";
            facts.Add(("Model's reason", reason));
        }

        if (item.DecidedBy is not null || item.DecisionNote is not null)
        {
            var decision = ThemeVisuals.Body(DecisionWords(item));
            decision.Name = "SelectedDecision";
            facts.Add(("Decision", decision));
        }

        var grid = new Grid { Name = "SelectedFacts", ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        ThemeBinding.BindLength(grid, "space.xl", x => grid.ColumnSpacing = x);
        ThemeBinding.BindLength(grid, "space.sm", x => grid.RowSpacing = x);
        for (var i = 0; i < facts.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = ThemeVisuals.Label(facts[i].Item1);
            label.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(label, i);
            var value = facts[i].Item2;
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }

        return grid;
    }

    private static void FillErase(StackPanel detail, MemoryInboxViewModel model)
    {
        var intro = new StackPanel
        {
            Children =
            {
                ThemeVisuals.Title("Erase an agent's memory"),
                Hint("Replaces notes in the agent's own private memory by tombstones and deletes the held inbox items for them. The earlier text stays in the Vault's git history for now. Company, project and hive notes are not touched."),
            },
        };
        ThemeBinding.BindLength(intro, "space.sm", x => intro.Spacing = x);
        detail.Children.Add(intro);
        if (model.EraseNotice.Length > 0)
        {
            detail.Children.Add(Notice(model.EraseNotice, "EraseNotice"));
        }

        var previewing = model.ErasePreviewing;
        var names = model.Agents.Select(a => a.Name).ToList();
        var agent = new ComboBox
        {
            Name = "EraseAgent",
            ItemsSource = names,
            SelectedIndex = model.EraseAgentId is { } id ? model.Agents.ToList().FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) : -1,
            IsEnabled = !previewing && !model.Busy,
            PlaceholderText = "Pick the agent",
        };
        AutomationProperties.SetName(agent, "Agent");
        agent.SelectionChanged += (_, _) =>
        {
            var index = agent.SelectedIndex;
            var chosen = index >= 0 && index < model.Agents.Count ? model.Agents[index].Id : null;
            if (!string.Equals(chosen, model.EraseAgentId, StringComparison.OrdinalIgnoreCase))
            {
                model.SetEraseAgent(chosen);
            }
        };

        var modes = new[] { "Notes by path", "Episodes before a date", "Every note in its private area" };
        var mode = new ComboBox { Name = "EraseMode", ItemsSource = modes, SelectedIndex = (int)model.EraseSelector, IsEnabled = !previewing && !model.Busy };
        AutomationProperties.SetName(mode, "What to erase");
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex >= 0 && (EraseMode)mode.SelectedIndex != model.EraseSelector)
            {
                model.SetEraseMode((EraseMode)mode.SelectedIndex);
            }
        };

        var fields = new List<(string, Control)> { ("Agent", agent), ("What to erase", mode) };
        if (model.EraseSelector == EraseMode.Paths)
        {
            var paths = ThemeVisuals.Input(new TextBox
            {
                Name = "ErasePaths",
                Text = model.ErasePathsText,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                PlaceholderText = "One note path per line, under agents/<agent>/memory/",
                IsReadOnly = previewing,
            });
            MonoBox(paths);

            // Room for a few paths before the box grows: two list rows high.
            ThemeBinding.BindLength(paths, "layout.listrow.height", x => paths.MinHeight = x * 2);
            AutomationProperties.SetName(paths, "Note paths");
            paths.TextChanged += (_, _) => model.ErasePathsText = paths.Text ?? "";
            fields.Add(("Notes", paths));
        }
        else if (model.EraseSelector == EraseMode.EpisodesBefore)
        {
            var before = ThemeVisuals.Input(new TextBox { Name = "EraseBefore", Text = model.EraseBeforeText, PlaceholderText = "yyyy-MM-dd", HorizontalAlignment = HorizontalAlignment.Left, IsReadOnly = previewing });
            ThemeBinding.BindLength(before, "layout.sidebar.width.expanded", x => before.MinWidth = x / 2);
            MonoBox(before);
            AutomationProperties.SetName(before, "Episodes before");
            before.TextChanged += (_, _) => model.EraseBeforeText = before.Text ?? "";
            fields.Add(("Before", before));
        }

        detail.Children.Add(Form(fields));

        if (!previewing)
        {
            var preview = ThemeVisuals.Primary(new Button { Name = "ErasePreviewButton", Content = "Erase…", IsEnabled = !model.Busy });
            preview.Click += (_, _) => model.PreviewErase();
            var close = ThemeVisuals.Secondary(new Button { Name = "EraseCloseButton", Content = "Close", IsEnabled = !model.Busy });
            close.Click += (_, _) => model.CloseErase();
            detail.Children.Add(Buttons(preview, close));
            return;
        }

        // The preview: nothing has been sent. Confirm turns on only once the agent's name is typed exactly.
        var warning = ThemeVisuals.Body(model.ErasePreviewText());
        warning.Name = "ErasePreviewText";
        var alert = Icon(IconKind.Alert);
        ThemeBinding.BindBrush(alert, BazaarIcon.ForegroundProperty, "color.text.danger");
        alert.VerticalAlignment = VerticalAlignment.Top;
        var warningLine = new StackPanel { Orientation = Orientation.Horizontal, Children = { alert, warning } };
        ThemeBinding.BindLength(warningLine, "space.sm", x => warningLine.Spacing = x);
        detail.Children.Add(ThemeVisuals.Well(warningLine));
        var name = model.EraseConfirmName ?? "";
        var confirmBox = ThemeVisuals.Input(new TextBox { Name = "EraseConfirmBox", Text = model.EraseConfirmText, PlaceholderText = "Type " + name + " to confirm", HorizontalAlignment = HorizontalAlignment.Left });
        confirmBox.MinWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize) / 2;
        AutomationProperties.SetName(confirmBox, "Type the agent's name to confirm");
        var confirm = ThemeVisuals.Secondary(new Button { Name = "EraseConfirmButton", Content = "Confirm erase", IsEnabled = model.CanConfirmErase });
        confirm.Classes.Add("danger");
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
        var back = ThemeVisuals.Secondary(new Button { Name = "EraseBackButton", Content = "Edit the order", IsEnabled = !model.Busy });
        back.Click += (_, _) =>
        {
            model.SetEraseMode(model.EraseSelector);
        };
        detail.Children.Add(confirmBox);
        detail.Children.Add(Buttons(confirm, back));
    }

    // A form's fields: the label in secondary text on the left, the control on the right, on the facts grid.
    private static Grid Form(List<(string Label, Control Field)> fields)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        ThemeBinding.BindLength(grid, "space.lg", x => grid.ColumnSpacing = x);
        ThemeBinding.BindLength(grid, "space.md", x => grid.RowSpacing = x);
        for (var i = 0; i < fields.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = ThemeVisuals.Label(fields[i].Label);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, i);
            var field = fields[i].Field;
            field.MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize);
            if (field is ComboBox)
            {
                field.HorizontalAlignment = HorizontalAlignment.Left;
            }

            Grid.SetRow(field, i);
            Grid.SetColumn(field, 1);
            grid.Children.Add(label);
            grid.Children.Add(field);
        }

        return grid;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(line, "space.sm", x => line.ItemSpacing = line.LineSpacing = x);
        foreach (var button in buttons)
        {
            line.Children.Add(button);
        }

        return line;
    }

    // One diff line: a marker cell (the sign on the health pair, doc 101 section 6, as the Git diff draws it) and the line in mono.
    private static Grid DiffRow(DiffLine line)
    {
        var (pair, words) = line.Mark switch
        {
            '+' => ("color.health.healthy", "Added line"),
            '-' => ("color.health.failing", "Removed line"),
            _ => (null, "Unchanged line"),
        };
        var sign = new TextBlock { Text = line.Mark.ToString(), HorizontalAlignment = HorizontalAlignment.Center };
        MonoText(sign);
        var cell = new Border { Child = sign };
        ThemeBinding.BindLength(cell, "space.lg", x => cell.Width = x);
        if (pair is not null)
        {
            ThemeBinding.BindBrush(cell, Border.BackgroundProperty, pair + ".background");
            ThemeBinding.BindBrush(sign, TextBlock.ForegroundProperty, pair + ".text");
        }

        var text = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap };
        MonoText(text);
        ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, "color.text.primary");
        Grid.SetColumn(text, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { cell, text } };
        ThemeBinding.BindLength(row, "space.sm", x => row.ColumnSpacing = x);
        AutomationProperties.SetName(row, words + ": " + line.Text);
        return row;
    }

    // A detail section: its heading, then the content a small space below.
    private static StackPanel Section(string heading, Control content)
    {
        var section = new StackPanel { Children = { ThemeVisuals.Heading(heading), content } };
        ThemeBinding.BindLength(section, "space.sm", x => section.Spacing = x);
        return section;
    }

    private static TextBox ReadOnlyBox(string name, string text)
    {
        var box = ThemeVisuals.Input(new TextBox
        {
            Name = name,
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
        });
        MonoBox(box);

        // A long note scrolls inside its box, about a sheet's width tall, so the box after it stays in reach.
        ThemeBinding.BindLength(box, "layout.sheet.width", x => box.MaxHeight = x);
        AutomationProperties.SetName(box, name == "ProposedText" ? "Proposed text" : "The note as it is now");
        return box;
    }

    // Machine text in a box (paths, dates, note text): the mono family at the mono size.
    private static void MonoBox(TextBox box)
    {
        box.Bind(TextBox.FontFamilyProperty, box.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(box, "font.size.mono", x => box.FontSize = x);
    }

    private static void MonoText(TextBlock block)
    {
        block.Bind(TextBlock.FontFamilyProperty, block.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(block, "font.size.mono", x => block.FontSize = x);
    }

    // A notice sunk into the pane: what happened and what to do, in body text on a well.
    private static Border Notice(string text, string name)
    {
        var body = ThemeVisuals.Body(text);
        body.Name = name;
        return ThemeVisuals.Well(body);
    }

    // A hint or explanation: secondary text held to the reading measure.
    private static TextBlock Hint(string text)
    {
        var hint = ThemeVisuals.Muted(text);
        hint.MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize);
        hint.HorizontalAlignment = HorizontalAlignment.Left;
        return hint;
    }

    // A machine value in mono at the caption size, muted, on one line: a path.
    private static TextBlock MonoCaption(string text)
    {
        var mono = ThemeVisuals.Mono(text);
        mono.TextTrimming = TextTrimming.CharacterEllipsis;
        mono.TextWrapping = TextWrapping.NoWrap;
        ThemeBinding.BindLength(mono, "font.size.caption", x => mono.FontSize = x);
        ThemeBinding.BindBrush(mono, TextBlock.ForegroundProperty, "color.text.muted");
        return mono;
    }

    // A decorative line icon in the secondary text colour.
    private static BazaarIcon Icon(IconKind kind)
    {
        var icon = new BazaarIcon { Kind = kind, IsDecorative = true };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.secondary");
        return icon;
    }

    // The list's side padding (lined up with the row text) and the given space above and below.
    private static Border Padded(Control child, string vertical)
    {
        var border = new Border { Child = child };
        ThemeBinding.BindPadding(border, "space.md", vertical);
        return border;
    }

    /// <summary>A status as the person reads it: one word in sentence case, never the server's lower-case code.</summary>
    internal static string StatusWord(string status) => status switch
    {
        "pending" => "Pending",
        "promoted" => "Promoted",
        "rejected" => "Rejected",
        "stale" => "Stale",
        "all" => "All",
        _ => Sentence(status.Replace('_', ' ')),
    };

    /// <summary>
    /// The state colour of a status (doc 100 section 4: health pairs for state pills, the word always beside it). A pending item waits on
    /// the owner (degraded, as a reviewed skill waits); a promoted one is written (healthy); a rejected or stale one wrote nothing and
    /// offers no action (unobserved, the quiet neutral).
    /// </summary>
    internal static PillState PillFor(string status) => status switch
    {
        "pending" => PillState.Degraded,
        "promoted" => PillState.Healthy,
        _ => PillState.Unobserved,
    };

    // What changes and for which agent, as a short phrase: "New note for Ada".
    private static string ChangeWords(InboxItemInfo item, string agent) => Sentence(OpWords(item)) + " for " + agent;

    private static string OpWords(InboxItemInfo item) => item.Kind == "failure_lesson" ? "new failure lesson" : item.Op switch
    {
        "create" => "new note",
        "rewrite" => "rewrite of a note",
        "deprecate" => "deprecation of a note",
        _ => item.Op.Replace('_', ' '),
    };

    private static IconKind OpIcon(InboxItemInfo item) => item.Kind == "failure_lesson" ? IconKind.Alert : item.Op switch
    {
        "create" => IconKind.Plus,
        "deprecate" => IconKind.Archive,
        _ => IconKind.Edit,
    };

    // The decision in words, read from the status first: a promote keeps its tier (T2 or T3) and the expiry sweep writes "expired" (doc 08
    // section 7.4), while a rejection's note is the owner's own reason, whatever it says.
    internal static string DecisionWords(InboxItemInfo item) => (item.Status, item.DecisionNote) switch
    {
        ("promoted", "T2" or "T3") => "Promoted to " + item.DecisionNote,
        ("stale", "expired") => "Expired before anyone decided it",
        ("rejected", { Length: > 0 } reason) => "Rejected: " + reason,
        (_, { Length: > 0 } note) => StatusWord(item.Status) + ": " + note,
        _ => StatusWord(item.Status),
    };

    private static string Sentence(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
