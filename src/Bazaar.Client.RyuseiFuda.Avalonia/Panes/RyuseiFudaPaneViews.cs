using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.RyuseiFuda.Orrery;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>The pane bodies of the RyuseiFuda panes. Each pane module registers its body with the pane registry.</summary>
internal static class RyuseiFudaPaneViews
{
    // Theme tokens (one theme file drives every head). Views bind to these, never to a fixed colour.
    private const string _borderToken = "Bazaar.brush.color.border.default";
    private const double _minColumnWidth = 116;
    private const string _secondaryTextToken = "Bazaar.brush.color.text.secondary";

    internal static ScrollViewer KanbanBoard(KanbanPaneViewModel kanban)
    {
        // Every column shares the pane's width equally and none is narrower than _minColumnWidth, so Backlog, Ready, In progress, Review and
        // Done are all on screen when the pane is wide enough, and scroll sideways (with a scroll bar that takes its own row) when it is not.
        var board = new UniformGrid { Rows = 1, MinWidth = _minColumnWidth * Math.Max(1, kanban.Columns.Count), Margin = new Thickness(0, 0, 0, 12) };
        foreach (var column in kanban.Columns)
        {
            var cards = new StackPanel { Spacing = 6 };
            cards.Children.Add(new TextBlock { Text = $"{column.Name} ({column.Cards.Count})", FontWeight = FontWeight.SemiBold });
            foreach (var card in column.Cards)
            {
                var label = card.IsBlocked ? $"{card.Title} [Blocked]" : card.Title;
                var content = new StackPanel { Spacing = 4 };
                content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                foreach (var chip in kanban.ChipsFor(card.Id))
                {
                    content.Children.Add(TriggerChip(chip));
                }

                var cardBorder = new Border
                {
                    Padding = new Thickness(8),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Child = content,
                };
                SetThemeBrush(cardBorder, Border.BorderBrushProperty, _borderToken);
                cards.Children.Add(cardBorder);
            }

            board.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 0), Child = cards });
        }

        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = board };
        scroll.AllowAutoHide = false;
        return scroll;
    }

    /// <summary>
    /// A read-only trigger chip on a card (doc 38, layer 1): kind, state and next fire on one line, the purpose below.
    /// Colours come from the theme tokens, so the chip follows the active theme.
    /// </summary>
    private static Border TriggerChip(RyuseiTaskChip chip)
    {
        var status = new TextBlock { Text = RyuseiChipRules.Status(chip), FontSize = 11 };
        var purpose = new TextBlock { Text = RyuseiChipRules.Purpose(chip), FontSize = 11, TextWrapping = TextWrapping.Wrap };
        SetThemeBrush(purpose, TextBlock.ForegroundProperty, _secondaryTextToken);

        var chipBorder = new Border
        {
            Padding = new Thickness(6, 4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Child = new StackPanel { Spacing = 2, Children = { status, purpose } },
        };
        SetThemeBrush(chipBorder, Border.BorderBrushProperty, _borderToken);
        return chipBorder;
    }

    /// <summary>
    /// Sets a brush property from a theme token. The brush is read from the application resources when the view is
    /// built, so the token must exist in the active theme. A token the theme does not define falls back to transparent,
    /// so the view still renders.
    /// </summary>
    private static void SetThemeBrush(AvaloniaObject target, AvaloniaProperty property, string token)
    {
        var app = Application.Current;
        var brush = app is not null && app.TryGetResource(token, app.ActualThemeVariant, out var value) && value is IBrush found
            ? found
            : Brushes.Transparent;
        target.SetValue(property, brush);
    }

    internal static StackPanel RyuseiSchedule(RyuseiSchedulePaneViewModel schedule)
    {
        var body = new StackPanel { Spacing = 6 };

        // Rebuilds the rows from the view model. Called once now and again after each change the server confirms.
        void Render()
        {
            body.Children.Clear();
            if (schedule.Schedule.Rows.Count == 0)
            {
                body.Children.Add(new TextBlock { Text = "No triggers scheduled.", Opacity = 0.7 });
            }

            foreach (var row in schedule.Schedule.Rows)
            {
                body.Children.Add(ScheduleRow(schedule, row, RenderAfter));
            }

            if (schedule.LastError is { } error)
            {
                body.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
            }
        }

        async Task RenderAfter(Task change)
        {
            await change.ConfigureAwait(true);
            Render();
        }

        Render();
        return body;
    }

    /// <summary>
    /// One trigger row with its Pause or Resume button. The button is disabled when no head supplied the actions, and
    /// only offers the action the row's state allows.
    /// </summary>
    private static Border ScheduleRow(RyuseiSchedulePaneViewModel schedule, RyuseiMicroRow row, Func<Task, Task> renderAfter)
    {
        var details = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = $"{row.KindLabel} · {row.StateLabel}", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = row.Purpose, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = $"{row.NextFireText} · {row.TargetsText}", Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
            },
        };

        var stack = new StackPanel { Spacing = 6, Children = { details } };
        if (string.Equals(row.State, "active", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(row.State, "paused", StringComparison.OrdinalIgnoreCase))
        {
            var paused = string.Equals(row.State, "paused", StringComparison.OrdinalIgnoreCase);
            var button = new Button
            {
                Content = paused ? "Resume" : "Pause",
                IsEnabled = schedule.CanChangeTriggers,
                HorizontalAlignment = HorizontalAlignment.Left,
                Tag = row.Id,
            };
            AutomationProperties.SetName(button, $"{(paused ? "Resume" : "Pause")} {row.KindLabel}");
            button.Click += (_, _) =>
            {
                var change = paused ? schedule.ResumeAsync(row.Id) : schedule.PauseAsync(row.Id);
                _ = renderAfter(change);
            };
            stack.Children.Add(button);
        }

        var rowBorder = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = stack,
        };
        SetThemeBrush(rowBorder, Border.BorderBrushProperty, _borderToken);
        return rowBorder;
    }


    /// <summary>
    /// The owner board commands body (doc 12): create or rename a board, pin a GC message, add or remove an edge. Each button
    /// runs its view model command and then shows the server's answer; the pickers only change what the next command sends.
    /// </summary>
    internal static StackPanel BoardCommands(KanbanBoardCommandsViewModel pane)
    {
        var body = new StackPanel { Spacing = 10 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(status, "Board command result");
        var board = new TextBlock { Opacity = 0.7 };

        void ShowStatus()
        {
            status.Text = pane.Message ?? string.Empty;
            status.FontWeight = pane.IsError ? FontWeight.SemiBold : FontWeight.Normal;
            board.Text = pane.ProjectId is { } id ? $"Board: {id:D}" : "No board selected.";
        }

        TextBox Field(string label, string value, Action<string> set)
        {
            var box = new TextBox { Text = value, PlaceholderText = label };
            AutomationProperties.SetName(box, label);
            box.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                {
                    set(box.Text ?? string.Empty);
                }
            };
            return box;
        }

        Button Command(string label, Func<Task> run)
        {
            var button = new Button { Content = label, IsEnabled = pane.CanCommand, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, label);
            button.Click += async (_, _) =>
            {
                await run().ConfigureAwait(true);
                ShowStatus();
            };
            return button;
        }

        ComboBox Picker(string label, Func<Guid?> get, Action<Guid?> set)
        {
            var combo = new ComboBox { ItemsSource = pane.Cards.Select(c => c.Title).ToList(), PlaceholderText = label, MinWidth = 200 };
            AutomationProperties.SetName(combo, label);
            if (get() is { } current && pane.Cards.ToList().FindIndex(c => c.Id == current) is var index and >= 0)
            {
                combo.SelectedIndex = index;
            }

            combo.SelectionChanged += (_, _) => set(combo.SelectedIndex >= 0 ? pane.Cards[combo.SelectedIndex].Id : null);
            return combo;
        }

        body.Children.Add(board);
        body.Children.Add(new TextBlock { Text = "Board", FontWeight = FontWeight.SemiBold });
        body.Children.Add(Field("Board name", pane.BoardName, v => pane.BoardName = v));
        body.Children.Add(Command("Create or rename board", () => pane.CreateBoardAsync()));

        body.Children.Add(new TextBlock { Text = "Pin a GC message", FontWeight = FontWeight.SemiBold });
        body.Children.Add(Field("Card title", pane.PinTitle, v => pane.PinTitle = v));
        body.Children.Add(Field("GC id", pane.PinGcId, v => pane.PinGcId = v));
        body.Children.Add(Field("Message id", pane.PinMessageId, v => pane.PinMessageId = v));
        body.Children.Add(Command("Pin card", () => pane.PinCardAsync()));

        body.Children.Add(new TextBlock { Text = "Dependency edge", FontWeight = FontWeight.SemiBold });
        body.Children.Add(Picker("Blocker (finishes first)", () => pane.BlockerId, v => pane.BlockerId = v));
        body.Children.Add(Picker("Blocked (waits)", () => pane.BlockedId, v => pane.BlockedId = v));
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { Command("Add edge", () => pane.AddEdgeAsync()), Command("Remove edge", () => pane.RemoveEdgeAsync()) },
        });

        body.Children.Add(status);
        ShowStatus();
        return body;
    }

    internal static StackPanel Criteria(KanbanCriteriaViewModel pane)
    {
        var body = new StackPanel { Spacing = 10 };
        var summary = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(summary, "Criteria summary");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(message, "Criteria message");
        var list = new StackPanel { Spacing = 8 };
        var refresh = new Button { Content = "Refresh", IsEnabled = pane.CanLoad, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(refresh, "Refresh criteria");

        void Render()
        {
            summary.Text = pane.Summary ?? string.Empty;
            message.Text = pane.Message ?? string.Empty;
            list.Children.Clear();
            foreach (var card in pane.Cards)
            {
                var section = new StackPanel { Spacing = 4 };
                var header = new TextBlock
                {
                    Text = $"{card.Title} · {card.Summary}",
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                };
                AutomationProperties.SetName(header, $"Card {card.Title}");
                section.Children.Add(header);
                foreach (var criterion in card.Criteria)
                {
                    // The words (Met, Not met) carry the state; the mark and the weight only repeat it, so colour is never the only cue.
                    var line = new TextBlock
                    {
                        Text = $"{(criterion.Passes ? "[x]" : "[ ]")} {criterion.Text} — {criterion.Status}",
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(16, 0, 0, 0),
                        FontWeight = criterion.Passes ? FontWeight.Normal : FontWeight.SemiBold,
                    };
                    AutomationProperties.SetName(line, $"Criterion {criterion.Text}");
                    section.Children.Add(line);
                    foreach (var step in criterion.Steps)
                    {
                        section.Children.Add(new TextBlock { Text = $"· {step}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(36, 0, 0, 0), Opacity = 0.8 });
                    }

                    var who = new TextBlock { Text = criterion.Verification, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(36, 0, 0, 0), Opacity = 0.7 };
                    section.Children.Add(who);
                }

                var border = new Border { Padding = new Thickness(8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = section };
                SetThemeBrush(border, Border.BorderBrushProperty, _borderToken);
                list.Children.Add(border);
            }
        }

        async Task LoadAsync()
        {
            await pane.LoadAsync().ConfigureAwait(true);
            Render();
        }

        refresh.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        body.Children.Add(refresh);
        body.Children.Add(summary);
        body.Children.Add(message);
        body.Children.Add(list);
        Render();
        // Read the board when the pane opens. A head with no client shows "not connected" instead of an empty list.
        body.AttachedToVisualTree += async (_, _) =>
        {
            if (pane.Cards.Count == 0 && pane.Message is null)
            {
                await LoadAsync().ConfigureAwait(true);
            }
        };
        return body;
    }

    internal static StackPanel Workday(WorkdayPaneViewModel workday)
    {
        var body = new StackPanel { Spacing = 10 };
        if (workday.Owners.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = "No tasks on the board.", Opacity = 0.7 });
            return body;
        }

        foreach (var owner in workday.Owners)
        {
            body.Children.Add(new TextBlock { Text = $"{owner.Name} ({owner.Tasks.Count})", FontWeight = FontWeight.SemiBold });
            foreach (var task in owner.Tasks)
            {
                body.Children.Add(new TextBlock
                {
                    Text = task.Line,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(16, 0, 0, 0),
                });
            }
        }

        return body;
    }

    internal static StackPanel Roadmap(RoadmapPaneViewModel roadmap)
    {
        var body = new StackPanel { Spacing = 10 };
        if (roadmap.DependencyCycle is { Count: > 0 } cycle)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Dependency cycle: " + string.Join(" → ", cycle),
                Foreground = Brushes.OrangeRed,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (roadmap.Phases.Count == 0 && roadmap.UnphasedObjectives.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = "No objectives yet.", Opacity = 0.7 });
        }

        foreach (var phase in roadmap.Phases)
        {
            body.Children.Add(new TextBlock { Text = $"{phase.Title} · {phase.Gate}", FontWeight = FontWeight.SemiBold });
            foreach (var objective in phase.Objectives)
            {
                body.Children.Add(new TextBlock { Text = objective.Line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 0, 0) });
            }
        }

        if (roadmap.UnphasedObjectives.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "Unphased", FontWeight = FontWeight.SemiBold });
            foreach (var objective in roadmap.UnphasedObjectives)
            {
                body.Children.Add(new TextBlock { Text = objective.Line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 0, 0) });
            }
        }

        return body;
    }
}
