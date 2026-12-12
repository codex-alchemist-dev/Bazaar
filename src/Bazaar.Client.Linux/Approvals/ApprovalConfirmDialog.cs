using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.DeviceApproval.Linux;

namespace Bazaar.Client.Linux.Approvals;

/// <summary>
/// The Linux confirm step (doc 32 section 5a.2): a modal that names the action and the first hex characters of its hash, with Approve and
/// Cancel. Escape, Cancel and closing the window all cancel; nothing is signed until Approve. It never fills in an answer itself, and
/// with no owner window to show over it answers <see cref="ConfirmChoice.Unavailable"/>.
/// </summary>
internal sealed class ApprovalConfirmDialog(Func<Window?> owner) : IApprovalConfirmation
{
    /// <summary>Builds the window. Separate from <see cref="ConfirmAsync"/> so a test can drive its buttons.</summary>
    public static Window Create(string reason, out Button approve, out Button cancel)
    {
        approve = new Button { Name = "ApproveButton", Content = "Approve", IsDefault = false, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(18, 6) };
        cancel = new Button { Name = "CancelButton", Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(18, 6) };
        var heading = new TextBlock { Text = "Sign with your approval key?", FontSize = 17, FontWeight = FontWeight.SemiBold };
        var body = new SelectableTextBlock { Name = "ApprovalReason", Text = reason, TextWrapping = TextWrapping.Wrap };
        var note = new TextBlock
        {
            Text = "Approving signs this exact action with the key in this computer's TPM. Cancel signs nothing.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        };
        var window = new Window
        {
            Title = "Approve",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    heading,
                    body,
                    note,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, approve } },
                },
            },
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close(ConfirmChoice.Cancelled);
            }
        };
        var approveButton = approve;
        var cancelButton = cancel;
        approveButton.Click += (_, _) => window.Close(ConfirmChoice.Approved);
        cancelButton.Click += (_, _) => window.Close(ConfirmChoice.Cancelled);
        return window;
    }

    /// <inheritdoc />
    public async ValueTask<ConfirmChoice> ConfirmAsync(string reason, CancellationToken cancellationToken)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (owner() is not { IsVisible: true } parent)
            {
                return ConfirmChoice.Unavailable;
            }

            var window = Create(reason, out _, out _);
            using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => window.Close(ConfirmChoice.Cancelled)));
            // Closing by the window's own X button returns null, which is a cancel.
            var result = await window.ShowDialog<ConfirmChoice?>(parent);
            return result ?? ConfirmChoice.Cancelled;
        });
    }
}
