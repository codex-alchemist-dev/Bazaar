using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The bodies of the mail panes. Every piece of mail text goes into a plain <see cref="TextBlock"/> through its Text property,
/// which never parses markup. A link is a text line, not a control that opens anything. Colours, sizes and spacing come from
/// theme tokens (doc 101 section 1.1): each message or row is a raised card with a hairline, metadata sits in the secondary
/// colour on its own line, and a DNS status is a state pill (word plus colour).
/// </summary>
internal static class MailPaneViews
{
    internal static Control Quarantine(QuarantinePaneViewModel pane)
    {
        var root = Stack("space.sm");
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
        var root = Stack("space.sm");
        if (pane.IsEmpty)
        {
            root.Children.Add(Empty(pane));
            return root;
        }

        foreach (var message in pane.Messages)
        {
            var body = Stack("space.xs");
            body.Children.Add(Text(message.Subject, FontWeight.SemiBold));

            // Sender and time each get their own place and colour instead of one joined meta string.
            var meta = Row("space.sm");
            meta.Children.Add(Secondary(message.From));
            meta.Children.Add(Muted(message.ReceivedAt));
            body.Children.Add(meta);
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
        var body = Stack("space.xs");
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
        var root = Stack("space.sm");
        if (pane.IsEmpty)
        {
            root.Children.Add(Empty(pane));
            return root;
        }

        root.Children.Add(Text((pane.Domain is null ? string.Empty : pane.Domain + ": ") + pane.Summary, FontWeight.SemiBold));
        foreach (var row in pane.Rows)
        {
            var line = Stack("space.xs");
            var head = Stack("space.sm", Orientation.Horizontal);
            head.Children.Add(Text(row.KindLabel, FontWeight.SemiBold));
            head.Children.Add(ThemeVisuals.Pill(row.StatusLabel, StatusPair(row.Status)));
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

    // The status word is the chip text, so colour is never the only signal; the colour comes from the health pairs.
    private static string StatusPair(MailDnsCheckStatus status) => status switch
    {
        MailDnsCheckStatus.Pass => "color.health.healthy",
        MailDnsCheckStatus.Warn => "color.health.degraded",
        MailDnsCheckStatus.Fail => "color.health.failing",
        _ => "color.health.unobserved",
    };

    // A row of short facts that wraps onto the next line in a narrow pane, so long text is never clipped at the pane edge.
    private static WrapPanel Row(string spacingToken)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(row, spacingToken, space =>
        {
            row.ItemSpacing = space;
            row.LineSpacing = space;
        });
        return row;
    }

    private static StackPanel Stack(string spacingToken, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }

    private static Border Card(string text, string name) => Card(Text(text, FontWeight.Normal), name);

    // A raised card with a hairline (doc 101 section 2): the medium radius and the middle spacing inside.
    private static Border Card(Control child, string name)
    {
        var border = new Border { BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.md");
        ThemeBinding.BindLength(border, "space.md", pad => border.Padding = new Thickness(pad));
        AutomationProperties.SetName(border, name);
        return border;
    }

    private static TextBlock Text(string text, FontWeight weight) =>
        new() { Text = text, FontWeight = weight, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Secondary(string text) => Small(text, "color.text.secondary");

    private static TextBlock Muted(string text) => Small(text, "color.text.muted");

    private static TextBlock Small(string text, string colourToken)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colourToken);
        return block;
    }
}
