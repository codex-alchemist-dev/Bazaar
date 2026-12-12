using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Support;

/// <summary>
/// Theme bindings for the support views. Colours, spacing and radii come from theme tokens only (one theme file drives every head) and
/// follow a live theme switch; words always show too.
/// </summary>
internal static class SupportVisuals
{
    internal static TextBlock Secondary(TextBlock block) => Colour(block, "color.text.secondary");

    internal static TextBlock Danger(TextBlock block) => Colour(block, "color.text.danger");

    /// <summary>A raised card: the raised surface, a hairline, the card radius and the medium padding.</summary>
    internal static Border Card(Control child, string name)
    {
        var card = new Border { Name = name, BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindPadding(card, "space.md", "space.md");
        return card;
    }

    /// <summary>A link chip: a pill with a strong hairline, so it reads as something to act on.</summary>
    internal static Border Chip(Control child)
    {
        var chip = new Border { Name = "LinkChip", BorderThickness = new Thickness(1), Child = child, HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindBrush(chip, Border.BorderBrushProperty, "color.border.strong");
        ThemeBinding.BindPadding(chip, "space.sm", "space.xs");
        chip.SizeChanged += (_, e) => chip.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return chip;
    }

    /// <summary>Binds a panel's spacing to a spacing token.</summary>
    internal static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    /// <summary>Gives <paramref name="control"/> a right margin of the small spacing token, for buttons in a row.</summary>
    internal static T Trailing<T>(T control)
        where T : Control
    {
        ThemeBinding.BindLength(control, "space.sm", space => control.Margin = new Thickness(0, 0, space, 0));
        return control;
    }

    private static TextBlock Colour(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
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

        var content = SupportVisuals.Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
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
            SupportVisuals.Secondary(block);
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run)
    {
        var button = SupportVisuals.Trailing(new Button { Content = text, Name = name });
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
        var list = SupportVisuals.Spaced(new StackPanel { Name = "TicketList" }, "space.sm");
        if (pane.Section == SupportSection.Queue)
        {
            list.Children.Add(QueueFilterRow(pane));
        }

        foreach (var ticket in pane.VisibleTickets)
        {
            var line = $"{ticket.Id}: {ticket.Subject}";
            var head = SupportVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.md");
            head.Children.Add(new TextBlock { Text = SupportWords.Status(ticket.Status), FontWeight = FontWeight.SemiBold, Name = "TicketStatus" });
            head.Children.Add(SupportVisuals.Secondary(new TextBlock { Text = SupportWords.Category(ticket.Category) }));
            head.Children.Add(SupportVisuals.Secondary(new TextBlock { Text = ticket.AssignedTo is null ? "Unassigned" : "Held by " + ticket.AssignedTo, Name = "TicketHolder" }));
            if (ticket.AgentOrigin)
            {
                head.Children.Add(SupportVisuals.Secondary(new TextBlock { Text = "Filed by an agent", Name = "AgentOriginTag" }));
            }

            var body = SupportVisuals.Spaced(new StackPanel(), "space.sm");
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
            var row = SupportVisuals.Card(body, $"TicketRow_{ticket.Id}");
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
        var box = SupportVisuals.Spaced(new StackPanel { Name = "TicketThread" }, "space.sm");
        switch (pane.Thread)
        {
            case ThreadState.Denied:
                box.Children.Add(SupportVisuals.Danger(new TextBlock { Text = "You may not read this ticket.", Name = "ThreadDenied" }));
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
            var label = new TextBlock { Text = $"{chip.Kind}: {chip.Label}", TextWrapping = TextWrapping.Wrap };
            if (!chip.CanOpen)
            {
                SupportVisuals.Secondary(label);
            }

            AutomationProperties.SetName(label, $"Link, {chip.Kind}: {chip.Label}");
            box.Children.Add(SupportVisuals.Chip(label));
        }

        foreach (var message in open.Messages.OrderBy(m => m.Seq))
        {
            var who = message.Internal ? $"{message.Author} (internal note, staff only)" : message.Author;
            var edited = message.Edited ? " (edited)" : string.Empty;
            var item = SupportVisuals.Spaced(new StackPanel { Name = $"Message_{message.Seq}" }, "space.xs");
            item.Children.Add(SupportVisuals.Secondary(new TextBlock { Text = who + edited }));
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
        var form = SupportVisuals.Spaced(new StackPanel { Name = "ReportForm" }, "space.sm");
        var incidents = SupportVisuals.Spaced(new StackPanel { Name = "KnownIncidents" }, "space.xs");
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
            form.Children.Add(SupportVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal, Name = "DraftLink", Children = { new TextBlock { Text = $"{link.Kind}: {link.Reference}", VerticalAlignment = VerticalAlignment.Center }, remove } }, "space.sm"));
        }

        var send = Action("Send", "SubmitButton", "Send report", () => pane.SubmitAsync());
        send.Classes.Add("primary");
        form.Children.Add(send);
        return form;
    }

    private static StackPanel Unsent(SupportPaneViewModel pane)
    {
        var box = SupportVisuals.Spaced(new StackPanel { Name = "UnsentList" }, "space.xs");
        box.Children.Add(new TextBlock { Text = "Waiting to send", FontWeight = FontWeight.SemiBold });
        foreach (var held in pane.Unsent)
        {
            box.Children.Add(Text($"Unsent: {held.Ticket.Subject}", "UnsentLine"));
        }

        return box;
    }
}
