using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Bazaar.Client.Chat.Abstractions;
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
        Spacing = 4;
        ThemeBinding.BindLength(this, "space.xs", gap => Spacing = gap);
        Margin = new Thickness(0, 2, 0, 2);
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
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
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        ThemeBinding.BindLength(row, "space.sm", gap => row.Spacing = gap);
        if (chip.StateHue >= 0)
        {
            var stripe = new Border { Width = 3, VerticalAlignment = VerticalAlignment.Stretch, CornerRadius = new CornerRadius(2) };
            ThemeBinding.BindBrush(stripe, Border.BackgroundProperty, $"color.hue.{chip.StateHue}");
            row.Children.Add(stripe);
        }

        var glyph = new TextBlock { Text = chip.Glyph, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(glyph, TextBlock.ForegroundProperty, "color.text.accent");
        row.Children.Add(glyph);
        row.Children.Add(ThemeVisuals.Label(chip.Caption));
        var title = new TextBlock { Text = chip.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        row.Children.Add(title);
        if (chip.StateLabel is { } state) row.Children.Add(ThemeVisuals.Pill(state, "color.badge.system"));
        if (chip.Detail is { } detail) row.Children.Add(ThemeVisuals.Muted(detail, small: true));

        var border = new Border { Child = row, BorderThickness = new Thickness(1), Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.background.surface");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.sm");
        ThemeBinding.BindPadding(border, "space.sm", "space.xs");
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
            preview.MaxWidth = 520;
            preview.IsVisible = false;
            var box = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4 };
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
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        AutomationPropertiesName(button, name);
        return button;
    }

    private Border Thumbnail(AttachmentChip chip)
    {
        var image = new Image { MaxHeight = 180, MaxWidth = 320, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        var caption = ThemeVisuals.Muted(chip.Detail is null ? chip.Title : $"{chip.Title} · {chip.Detail}", small: true);
        var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4 };
        stack.Children.Add(image);
        stack.Children.Add(caption);
        var border = new Border { Child = stack, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.md");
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
