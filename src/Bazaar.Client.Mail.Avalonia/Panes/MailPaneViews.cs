using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The bodies of the mail panes. Every piece of mail text goes into a plain <see cref="TextBlock"/> through its Text property,
/// which never parses markup. A link is a text line, not a control that opens anything. Colours come from theme tokens.
/// </summary>
internal static class MailPaneViews
{
    private const string _borderToken = "Bazaar.brush.color.border.default";
    private const string _secondaryTextToken = "Bazaar.brush.color.text.secondary";

    internal static Control Quarantine(QuarantinePaneViewModel pane)
    {
        var root = new StackPanel { Spacing = 8 };
        if (pane.IsEmpty)
        {
            root.Children.Add(Empty(pane));
            return root;
        }

        root.Children.Add(Text(pane.DigestSummary, FontWeight.SemiBold));
        if (pane.TopSenderDomains.Count > 0)
        {
            root.Children.Add(Secondary("Top sender domains: " + string.Join(", ", pane.TopSenderDomains.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Domain} ({d.Count})")))));
        }

        foreach (var item in pane.Items)
        {
            root.Children.Add(Card(item.Summary, item.Summary));
        }

        if (pane.HiddenItemCount > 0)
        {
            root.Children.Add(Secondary(string.Create(CultureInfo.InvariantCulture, $"{pane.HiddenItemCount} more not shown.")));
        }

        return root;
    }

    internal static Control Mailbox(MailboxPaneViewModel pane)
    {
        var root = new StackPanel { Spacing = 8 };
        if (pane.IsEmpty)
        {
            root.Children.Add(Empty(pane));
            return root;
        }

        foreach (var message in pane.Messages)
        {
            var body = new StackPanel { Spacing = 2 };
            body.Children.Add(Text(message.Subject, FontWeight.SemiBold));
            body.Children.Add(Secondary($"{message.From} - {message.ReceivedAt}"));
            body.Children.Add(Text(message.Text, FontWeight.Normal));
            foreach (var link in message.Links)
            {
                body.Children.Add(Secondary("Link, not opened - " + link.Display));
            }

            if (message.HiddenLinkCount > 0)
            {
                body.Children.Add(Secondary(string.Create(CultureInfo.InvariantCulture, $"{message.HiddenLinkCount} more links not shown.")));
            }

            root.Children.Add(Card(body, $"{message.Subject} from {message.From}"));
        }

        if (pane.HiddenMessageCount > 0)
        {
            root.Children.Add(Secondary(string.Create(CultureInfo.InvariantCulture, $"{pane.HiddenMessageCount} more messages not shown.")));
        }

        return root;
    }

    internal static Control Approval(MailApprovalPaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(Text("Needs your approval: " + pane.Reason, FontWeight.SemiBold));
        body.Children.Add(Text("From: " + pane.From, FontWeight.Normal));
        body.Children.Add(Text("To: " + string.Join(", ", pane.Recipients) + (pane.HiddenRecipientCount > 0 ? string.Create(CultureInfo.InvariantCulture, $" and {pane.HiddenRecipientCount} more") : string.Empty), FontWeight.Normal));
        body.Children.Add(Text("Subject: " + pane.Subject, FontWeight.Normal));
        body.Children.Add(Text(pane.Body, FontWeight.Normal));
        body.Children.Add(Secondary("Footer: " + pane.FooterPreview));
        if (pane.ApprovalId is not null)
        {
            body.Children.Add(Secondary("Approval: " + pane.ApprovalId));
        }

        body.Children.Add(Secondary("Approve or reject this send in Approvals."));
        return Card(body, "Mail send approval: " + pane.Subject);
    }

    internal static Control Dns(MailDnsPaneViewModel pane)
    {
        var root = new StackPanel { Spacing = 8 };
        if (pane.IsEmpty)
        {
            root.Children.Add(Empty(pane));
            return root;
        }

        root.Children.Add(Text((pane.Domain is null ? string.Empty : pane.Domain + ": ") + pane.Summary, FontWeight.SemiBold));
        foreach (var row in pane.Rows)
        {
            var line = new StackPanel { Spacing = 2 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            head.Children.Add(Text(row.KindLabel, FontWeight.SemiBold));
            head.Children.Add(Chip(row.StatusLabel));
            line.Children.Add(head);
            line.Children.Add(Text(row.Detail, FontWeight.Normal));
            if (row.Fix is not null)
            {
                line.Children.Add(Secondary("Fix: " + row.Fix));
            }

            root.Children.Add(Card(line, $"{row.KindLabel}, {row.StatusLabel}: {row.Detail}"));
        }

        return root;
    }

    private static TextBlock Empty(Bazaar.Client.Mail.IMailPaneViewModel pane) => Secondary(pane.EmptyText);

    private static Border Chip(string label)
    {
        var chip = new Border
        {
            Padding = new Thickness(6, 1),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new TextBlock { Text = label, FontSize = 11 },
        };
        SetThemeBrush(chip, Border.BorderBrushProperty, _borderToken);
        return chip;
    }

    private static Border Card(string text, string name) => Card(Text(text, FontWeight.Normal), name);

    private static Border Card(Control child, string name)
    {
        var border = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = child,
        };
        SetThemeBrush(border, Border.BorderBrushProperty, _borderToken);
        AutomationProperties.SetName(border, name);
        return border;
    }

    private static TextBlock Text(string text, FontWeight weight) =>
        new() { Text = text, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Secondary(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        SetThemeBrush(block, TextBlock.ForegroundProperty, _secondaryTextToken);
        return block;
    }

    private static void SetThemeBrush(AvaloniaObject target, AvaloniaProperty property, string token)
    {
        var app = Application.Current;
        var brush = app is not null && app.TryGetResource(token, app.ActualThemeVariant, out var value) && value is IBrush found
            ? found
            : Brushes.Transparent;
        target.SetValue(property, brush);
    }
}
