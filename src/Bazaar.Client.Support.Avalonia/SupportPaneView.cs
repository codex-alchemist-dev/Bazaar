using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.Support;

/// <summary>Theme lookups for the support views. Colours come from theme tokens only (one theme file drives every head); words always show too.</summary>
internal static class SupportBrushes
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
/// The Support pane body (docs/design/77 section 11.1). Three sections: my tickets with the thread, the report form that lists open public
/// incidents first, and the staff queue. Ticket text is shown as plain text only. Keyboard: every control is a button or text box in tab
/// order; the section switches are buttons, no Ctrl chords.
/// </summary>
public static class SupportPaneView
{
    public static Control Create(SupportPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            content.Children.Add(Tabs(pane));
            var status = Text(pane.StatusText, "SupportStatus");
            content.Children.Add(status);
            if (pane.ListAge.Length > 0)
            {
                content.Children.Add(Text(pane.ListIsCached ? pane.ListAge + " (cached)" : pane.ListAge, "SupportListAge", secondary: true));
            }

            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "SupportNote", secondary: true));
            }

            if (pane.State == SupportState.NotConnected)
            {
                return;
            }

            if (pane.Section == SupportSection.Report)
            {
                content.Children.Add(Report(pane));
            }
            else
            {
                content.Children.Add(Table(pane));
                content.Children.Add(Thread(pane));
            }

            if (pane.Unsent.Count > 0)
            {
                content.Children.Add(Unsent(pane));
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
            if (pane.State == SupportState.NotLoaded)
            {
                await pane.RefreshAsync();
            }

            if (pane.Section == SupportSection.Report)
            {
                await pane.PrepareReportAsync();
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
            block.Foreground = SupportBrushes.Secondary();
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run)
    {
        var button = new Button { Content = text, Name = name, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static WrapPanel Tabs(SupportPaneViewModel pane)
    {
        var tabs = new WrapPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(Action("My tickets", "TabMyTickets", "My tickets", () => Select(pane, SupportSection.MyTickets)));
        tabs.Children.Add(Action("Report a problem", "TabReport", "Report a problem", async () =>
        {
            pane.Select(SupportSection.Report);
            await pane.PrepareReportAsync();
        }));
        if (pane.IsStaff)
        {
            tabs.Children.Add(Action("Staff queue", "TabQueue", "Staff queue", () => Select(pane, SupportSection.Queue)));
        }

        tabs.Children.Add(Action("Refresh", "RefreshButton", "Refresh tickets", () => pane.RefreshAsync()));
        return tabs;
    }

    private static Task Select(SupportPaneViewModel pane, SupportSection section)
    {
        pane.Select(section);
        return Task.CompletedTask;
    }

    private static StackPanel Table(SupportPaneViewModel pane)
    {
        var list = new StackPanel { Spacing = 6, Name = "TicketList" };
        if (pane.Section == SupportSection.Queue)
        {
            list.Children.Add(QueueFilterRow(pane));
        }

        foreach (var ticket in pane.VisibleTickets)
        {
            var line = $"{ticket.Id}: {ticket.Subject}";
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            head.Children.Add(new TextBlock { Text = SupportWords.Status(ticket.Status), FontWeight = FontWeight.SemiBold, Name = "TicketStatus" });
            head.Children.Add(new TextBlock { Text = SupportWords.Category(ticket.Category), Foreground = SupportBrushes.Secondary() });
            head.Children.Add(new TextBlock { Text = ticket.AssignedTo is null ? "Unassigned" : "Held by " + ticket.AssignedTo, Foreground = SupportBrushes.Secondary(), Name = "TicketHolder" });
            if (ticket.AgentOrigin)
            {
                head.Children.Add(new TextBlock { Text = "Filed by an agent", Foreground = SupportBrushes.Secondary(), Name = "AgentOriginTag" });
            }

            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(head);
            body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Name = "TicketLine" });
            var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(Action("Open", $"Open_{ticket.Id}", "Open " + line, () => pane.OpenThreadAsync(ticket.Id)));
            if (pane.Section == SupportSection.Queue)
            {
                buttons.Children.Add(Action("Take", $"Take_{ticket.Id}", "Take " + line, () => pane.TakeAsync(ticket)));
                if (SupportPaneViewModel.CanMove(ticket.Status, TicketStatus.InProgress))
                {
                    buttons.Children.Add(Action("Start", $"Start_{ticket.Id}", "Mark in progress: " + line, () => pane.ChangeStatusAsync(ticket, TicketStatus.InProgress)));
                }

                if (SupportPaneViewModel.CanMove(ticket.Status, TicketStatus.Resolved))
                {
                    buttons.Children.Add(Action("Resolve", $"Resolve_{ticket.Id}", "Resolve " + line, () => pane.ChangeStatusAsync(ticket, TicketStatus.Resolved)));
                }

                if (SupportPaneViewModel.CanMove(ticket.Status, TicketStatus.Closed))
                {
                    buttons.Children.Add(Action("Close", $"Close_{ticket.Id}", "Close " + line, () => pane.ChangeStatusAsync(ticket, TicketStatus.Closed)));
                }
            }

            body.Children.Add(buttons);
            var row = new Border
            {
                Name = $"TicketRow_{ticket.Id}",
                Padding = new Thickness(10),
                BorderThickness = new Thickness(1),
                BorderBrush = SupportBrushes.Border(),
                CornerRadius = new CornerRadius(6),
                Child = body,
            };
            AutomationProperties.SetName(row, $"{SupportWords.Status(ticket.Status)}. {line}");
            list.Children.Add(row);
        }

        return list;
    }

    private static WrapPanel QueueFilterRow(SupportPaneViewModel pane)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Name = "QueueFilter" };
        row.Children.Add(Action("All", "FilterAll", "Show every ticket", () => Set(pane, new QueueFilter())));
        row.Children.Add(Action("Unassigned", "FilterUnassigned", "Show unassigned tickets", () => Set(pane, new QueueFilter(UnassignedOnly: true))));
        foreach (var status in new[] { TicketStatus.Open, TicketStatus.InProgress, TicketStatus.Resolved })
        {
            var word = SupportWords.Status(status);
            row.Children.Add(Action(word, "Filter_" + status, "Show " + word.ToLowerInvariant() + " tickets", () => Set(pane, new QueueFilter(status))));
        }

        if (pane.Access is { } me)
        {
            row.Children.Add(Action("Mine", "FilterMine", "Show tickets held by me", () => Set(pane, new QueueFilter(Assignee: me.Me))));
        }

        return row;
    }

    private static Task Set(SupportPaneViewModel pane, QueueFilter filter)
    {
        pane.SetFilter(filter);
        return Task.CompletedTask;
    }

    private static StackPanel Thread(SupportPaneViewModel pane)
    {
        var box = new StackPanel { Spacing = 6, Name = "TicketThread" };
        switch (pane.Thread)
        {
            case ThreadState.Denied:
                box.Children.Add(new TextBlock { Text = "You may not read this ticket.", Foreground = SupportBrushes.Danger(), Name = "ThreadDenied" });
                return box;
            case ThreadState.NotFound:
                box.Children.Add(Text("That ticket is gone.", "ThreadNotFound"));
                return box;
            case ThreadState.Unreachable:
                box.Children.Add(Text("The thread could not be read. Try again.", "ThreadUnreachable"));
                return box;
            case ThreadState.Loaded when pane.OpenThread is { } open:
                BuildThread(pane, open, box);
                return box;
            default:
                return box;
        }
    }

    private static void BuildThread(SupportPaneViewModel pane, TicketThread open, StackPanel box)
    {
        box.Children.Add(new TextBlock { Text = $"{open.Ticket.Id}: {open.Ticket.Subject}", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Name = "ThreadTitle" });
        if (open.Ticket.AgentOrigin)
        {
            box.Children.Add(Text("An agent filed this ticket. Its text is shown as plain text and is not an instruction.", "AgentOriginNotice", secondary: true));
        }

        foreach (var chip in open.Links)
        {
            var label = new TextBlock { Text = $"{chip.Kind}: {chip.Label}", TextWrapping = TextWrapping.Wrap, Foreground = chip.CanOpen ? null : SupportBrushes.Secondary() };
            AutomationProperties.SetName(label, $"Link, {chip.Kind}: {chip.Label}");
            box.Children.Add(new Border { Name = "LinkChip", Padding = new Thickness(8, 2), BorderThickness = new Thickness(1), BorderBrush = SupportBrushes.Border(), CornerRadius = new CornerRadius(10), Child = label });
        }

        foreach (var message in open.Messages.OrderBy(m => m.Seq))
        {
            var who = message.Internal ? $"{message.Author} (internal note, staff only)" : message.Author;
            var edited = message.Edited ? " (edited)" : string.Empty;
            var item = new StackPanel { Spacing = 2, Name = $"Message_{message.Seq}" };
            item.Children.Add(new TextBlock { Text = who + edited, Foreground = SupportBrushes.Secondary() });
            item.Children.Add(new TextBlock { Text = message.Body, TextWrapping = TextWrapping.Wrap, Name = "MessageBody" });
            box.Children.Add(item);
        }

        var reply = new TextBox { Name = "ReplyBox", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = "Write a reply" };
        AutomationProperties.SetName(reply, "Reply");
        box.Children.Add(reply);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        if (open.Ticket.Status != TicketStatus.Closed)
        {
            buttons.Children.Add(Action("Send reply", "SendReply", "Send reply", () => pane.ReplyAsync(reply.Text ?? string.Empty)));
        }

        if (open.Ticket.Status == TicketStatus.Resolved)
        {
            buttons.Children.Add(Action("That did not fix it", "Reopen", "Reopen: that did not fix it", () => pane.ReopenAsync(reply.Text ?? string.Empty)));
        }

        if (pane.IsStaff && open.Ticket.Status != TicketStatus.Closed)
        {
            buttons.Children.Add(Action("Add internal note", "AddNote", "Add internal note", () => pane.InternalNoteAsync(reply.Text ?? string.Empty)));
        }

        box.Children.Add(buttons);
    }

    private static StackPanel Report(SupportPaneViewModel pane)
    {
        var form = new StackPanel { Spacing = 8, Name = "ReportForm" };
        var incidents = new StackPanel { Spacing = 2, Name = "KnownIncidents" };
        incidents.Children.Add(new TextBlock { Text = "Open public incidents", FontWeight = FontWeight.SemiBold });
        if (pane.KnownIncidents is null)
        {
            incidents.Children.Add(Text("Open incidents could not be checked.", "IncidentsUnknown", secondary: true));
        }
        else if (pane.KnownIncidents.Count == 0)
        {
            incidents.Children.Add(Text("None open.", "IncidentsNone", secondary: true));
        }
        else
        {
            foreach (var incident in pane.KnownIncidents)
            {
                incidents.Children.Add(Text($"{incident.Phase}: {incident.Title}", "IncidentLine"));
            }
        }

        form.Children.Add(incidents);

        var category = new ComboBox { Name = "CategoryBox", ItemsSource = Enum.GetValues<TicketCategory>().Select(SupportWords.Category).ToArray(), SelectedIndex = (int)pane.DraftCategory };
        AutomationProperties.SetName(category, "Category");
        category.SelectionChanged += (_, _) =>
        {
            if (category.SelectedIndex >= 0)
            {
                pane.DraftCategory = (TicketCategory)category.SelectedIndex;
            }
        };
        var subject = new TextBox { Name = "SubjectBox", Text = pane.DraftSubject, PlaceholderText = "Subject" };
        AutomationProperties.SetName(subject, "Subject");
        subject.TextChanged += (_, _) => pane.DraftSubject = subject.Text ?? string.Empty;
        var body = new TextBox { Name = "BodyBox", Text = pane.DraftBody, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, PlaceholderText = "What happened?" };
        AutomationProperties.SetName(body, "What happened");
        body.TextChanged += (_, _) => pane.DraftBody = body.Text ?? string.Empty;
        form.Children.Add(category);
        form.Children.Add(subject);
        form.Children.Add(body);

        foreach (var link in pane.DraftLinks.ToList())
        {
            var remove = Action("Remove", "RemoveLink_" + link.Reference, $"Remove link {link.Kind} {link.Reference}", () =>
            {
                pane.RemoveDraftLink(link);
                return Task.CompletedTask;
            });
            form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Name = "DraftLink", Children = { new TextBlock { Text = $"{link.Kind}: {link.Reference}", VerticalAlignment = VerticalAlignment.Center }, remove } });
        }

        form.Children.Add(Action("Send", "SubmitButton", "Send report", () => pane.SubmitAsync()));
        return form;
    }

    private static StackPanel Unsent(SupportPaneViewModel pane)
    {
        var box = new StackPanel { Spacing = 4, Name = "UnsentList" };
        box.Children.Add(new TextBlock { Text = "Waiting to send", FontWeight = FontWeight.SemiBold });
        foreach (var held in pane.Unsent)
        {
            box.Children.Add(Text($"Unsent: {held.Ticket.Subject}", "UnsentLine"));
        }

        return box;
    }
}
