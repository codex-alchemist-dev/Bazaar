using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat.Attachments.Avalonia;

/// <summary>
/// The chips of one message's attachments (docs/design/27, GC message pipeline item 6): a card chip with its column, a PR link chip, a Vault
/// doc chip that expands into a preview, an image thumbnail or a file chip. Text comes from the frozen snapshot; only a thumbnail and a
/// preview are read live, under the viewer's own rights.
/// </summary>
public sealed class AttachmentStrip : StackPanel
{
    private readonly ChatAttachmentServices _services;
    private readonly Func<Visual, Uri, Task> _open;

    internal AttachmentStrip(IReadOnlyList<ChatAttachment> attachments, ChatAttachmentServices services, Func<Visual, Uri, Task> open)
    {
        _services = services;
        _open = open;
        Orientation = Orientation.Vertical;
        ThemeBinding.BindLength(this, "space.xs", gap => Spacing = gap);
        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(chips, "space.sm", gap => { chips.ItemSpacing = gap; chips.LineSpacing = gap; });
        AutomationPropertiesName(this, "Attachments");
        Chips = [.. attachments.Select(ChatAttachmentDisplay.Describe)];
        foreach (AttachmentChip chip in Chips)
        {
            if (chip.IsImage && _services.Blobs is not null) Children.Add(Thumbnail(chip));
            else chips.Children.Add(Chip(chip));
        }

        if (chips.Children.Count > 0) Children.Insert(0, chips);
    }

    /// <summary>The chips as drawn, in order, for tests.</summary>
    internal IReadOnlyList<AttachmentChip> Chips { get; }

    private Control Chip(AttachmentChip chip)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(row, "space.sm", gap => row.Spacing = gap);
        row.Children.Add(AttachmentVisuals.Icon(AttachmentVisuals.KindIcon(chip.Attachment)));
        row.Children.Add(ThemeVisuals.Label(chip.Caption));
        row.Children.Add(AttachmentVisuals.Title(chip.Title, ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize) * 0.7));
        if (chip.StateLabel is { } state) row.Children.Add(AttachmentVisuals.StateWord(state));
        if (chip.Detail is { } detail) row.Children.Add(ThemeVisuals.Muted(detail, small: true));

        var border = AttachmentVisuals.Chip(row);
        AutomationPropertiesName(border, $"{chip.Caption}: {chip.Title}");

        if (chip.Link is { } link)
        {
            // A button, so the link opens from the keyboard as well as the pointer.
            var open = Clickable(border, $"Open {chip.Title}");
            ToolTip.SetTip(open, link.AbsoluteUri);
            open.Click += async (_, e) =>
            {
                e.Handled = true;
                await _open(open, link);
            };
            return open;
        }

        if (chip.VaultPath is { } path && _services.VaultPreviews is { } previews)
        {
            var preview = ThemeVisuals.Muted(string.Empty, small: true);
            preview.TextWrapping = TextWrapping.Wrap;
            preview.MaxWidth = ThemeVisuals.ReadingMeasure(ThemeVisuals.BodySize);
            preview.IsVisible = false;
            var box = new StackPanel { Orientation = Orientation.Vertical };
            ThemeBinding.BindLength(box, "space.xs", gap => box.Spacing = gap);
            border.Child = null;
            box.Children.Add(row);
            box.Children.Add(preview);
            border.Child = box;
            var toggle = Clickable(border, $"Preview {chip.Title}");
            ToolTip.SetTip(toggle, "Show a preview");
            bool loaded = false;
            toggle.Click += async (_, e) =>
            {
                e.Handled = true;
                await TogglePreviewAsync();
            };

            async Task TogglePreviewAsync()
            {
                preview.IsVisible = !preview.IsVisible;
                if (!preview.IsVisible || loaded) return;
                loaded = true;
                preview.Text = "Loading preview…";
                string? text = null;
                try
                {
                    text = await previews.PreviewAsync(path, chip.Title, CancellationToken.None);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    // Shown as no preview below.
                }

                preview.Text = string.IsNullOrWhiteSpace(text) ? "No preview" : text;
            }

            return toggle;
        }

        return border;
    }

    private static Button Clickable(Border chip, string name)
    {
        var button = new Button
        {
            Content = chip,
            Padding = default,
            BorderThickness = default,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        // The chip carries the look; the button only adds the keyboard and the pointer.
        button.Classes.Add("subtle");
        AutomationPropertiesName(button, name);
        return button;
    }

    private Border Thumbnail(AttachmentChip chip)
    {
        var image = new Image { MaxHeight = 180, MaxWidth = 320, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        // The name and the detail each get their own place, never one string joined by a dot (doc 101 section 1.1).
        var caption = ThemeVisuals.Muted(chip.Title, small: true);
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Children = { AttachmentVisuals.Icon(IconKind.Attach, ThemeVisuals.LabelSize), caption } };
        ThemeBinding.BindLength(meta, "space.xs", gap => meta.Spacing = gap);
        if (chip.Detail is { } detail) meta.Children.Add(ThemeVisuals.Caption(detail));
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        ThemeBinding.BindLength(stack, "space.xs", gap => stack.Spacing = gap);
        stack.Children.Add(image);
        stack.Children.Add(meta);
        var border = AttachmentVisuals.Chip(stack);
        border.HorizontalAlignment = HorizontalAlignment.Left;
        ThemeBinding.BindPadding(border, "space.sm", "space.sm");
        AutomationPropertiesName(border, $"Image: {chip.Title}");
        _ = LoadAsync();
        return border;

        async Task LoadAsync()
        {
            byte[]? bytes = null;
            try
            {
                bytes = await _services.Blobs!.DownloadAsync(chip.Attachment.Id, ChatAttachmentDisplay.MaxThumbnailBytes, CancellationToken.None);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                // A thumbnail that cannot be read leaves the caption.
            }

            if (bytes is null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    using var stream = new MemoryStream(bytes);
                    image.Source = new Bitmap(stream);
                    ThumbnailLoaded = true;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
                {
                    caption.Text = chip.Title + " (cannot show this image)";
                }
            });
        }
    }

    /// <summary>True once a thumbnail has been decoded, for tests.</summary>
    internal bool ThumbnailLoaded { get; private set; }

    private static void AutomationPropertiesName(Control control, string name) =>
        global::Avalonia.Automation.AutomationProperties.SetName(control, name);
}
