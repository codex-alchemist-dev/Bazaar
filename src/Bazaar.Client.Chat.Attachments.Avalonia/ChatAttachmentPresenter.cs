using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat.Attachments.Avalonia;

/// <summary>A file the person picked: its name, bytes and a media type guessed from its extension.</summary>
public sealed record PickedFile(string Name, byte[] Content, string? MediaType);

/// <summary>
/// The attachments module's drawing of a chat (docs/design/27, GC message pipeline items 6 and 7): the chip strip under each message, the
/// attach button beside the draft and the tray of waiting attachments with the card picker above it.
/// </summary>
public sealed class ChatAttachmentPresenter : IChatAttachmentPresenter
{
    private readonly ConditionalWeakTable<IChatAttachmentDraft, ComposerState> _states = [];

    public ChatAttachmentPresenter(ChatAttachmentServices services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>What the presenter reads from and writes to.</summary>
    public ChatAttachmentServices Services { get; }

    /// <summary>Opens a link; the default asks the top level's launcher (system browser). Replaced in tests.</summary>
    internal Func<Visual, Uri, Task> OpenLink { get; set; } = async (visual, uri) =>
    {
        if (TopLevel.GetTopLevel(visual)?.Launcher is { } launcher) await launcher.LaunchUriAsync(uri);
    };

    /// <summary>Asks the person for a file; the default uses the top level's storage provider. Replaced in tests.</summary>
    internal Func<Visual, long, Task<PickedFile?>> PickFile { get; set; } = PickWithStorageProviderAsync;

    /// <inheritdoc />
    public Control? CreateStrip(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.HasAttachments ? new AttachmentStrip(line.Attachments, Services, (v, u) => OpenLink(v, u)) : null;
    }

    /// <inheritdoc />
    public Control? CreateAttachButton(IChatAttachmentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Services.Cards is null && Services.Blobs is null) return null;
        var state = _states.GetValue(draft, d => new ComposerState(this, d));
        return state.AttachButton;
    }

    /// <inheritdoc />
    public Control? CreatePendingTray(IChatAttachmentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var state = _states.GetValue(draft, d => new ComposerState(this, d));
        return state.Tray;
    }

    /// <summary>The composer state of a draft, for tests.</summary>
    internal ComposerState? StateOf(IChatAttachmentDraft draft) => _states.TryGetValue(draft, out var state) ? state : null;

    private static async Task<PickedFile?> PickWithStorageProviderAsync(Visual anchor, long maxBytes)
    {
        if (TopLevel.GetTopLevel(anchor)?.StorageProvider is not { CanOpen: true } storage) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = "Attach a file" });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new ChatAttachmentException("The file is larger than this server accepts.");
            buffer.Write(chunk, 0, read);
        }

        return new PickedFile(files[0].Name, buffer.ToArray(), MediaTypes.FromName(files[0].Name));
    }

    /// <summary>The attach controls of one draft: the button, the chooser, the card picker, the waiting chips and the upload line.</summary>
    internal sealed class ComposerState
    {
        private readonly ChatAttachmentPresenter _owner;
        private readonly IChatAttachmentDraft _draft;
        private readonly WrapPanel _pending = new() { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        private readonly StackPanel _chooser = new() { Orientation = Orientation.Horizontal, IsVisible = false, Spacing = 8 };
        private readonly StackPanel _picker = new() { Orientation = Orientation.Vertical, IsVisible = false };
        private readonly ItemsControl _cardList = new();
        private readonly TextBlock _status;
        private IReadOnlyList<CardChoice> _cards = [];

        internal ComposerState(ChatAttachmentPresenter owner, IChatAttachmentDraft draft)
        {
            _owner = owner;
            _draft = draft;
            _status = ThemeVisuals.Muted(string.Empty, small: true);
            _status.IsVisible = false;

            AttachButton = ThemeVisuals.Secondary(new Button { Content = "+", VerticalAlignment = VerticalAlignment.Stretch });
            global::Avalonia.Automation.AutomationProperties.SetName(AttachButton, "Attach");
            ToolTip.SetTip(AttachButton, "Attach a card or a file");
            AttachButton.Click += (_, _) => _chooser.IsVisible = !_chooser.IsVisible;

            ThemeBinding.BindLength(_chooser, "space.sm", gap => _chooser.Spacing = gap);
            if (owner.Services.Cards is not null)
            {
                CardButton = ThemeVisuals.Secondary(new Button { Content = "▣ Card" });
                global::Avalonia.Automation.AutomationProperties.SetName(CardButton, "Attach a card");
                CardButton.Click += async (_, _) => await OpenCardPickerAsync();
                _chooser.Children.Add(CardButton);
            }

            if (owner.Services.Blobs is not null)
            {
                FileButton = ThemeVisuals.Secondary(new Button { Content = "▤ File" });
                global::Avalonia.Automation.AutomationProperties.SetName(FileButton, "Attach a file");
                FileButton.Click += async (_, _) => await PickFileAsync();
                _chooser.Children.Add(FileButton);
            }

            Filter = ThemeVisuals.Input(new TextBox { PlaceholderText = "Filter cards", MinWidth = 240 });
            global::Avalonia.Automation.AutomationProperties.SetName(Filter, "Card filter");
            Filter.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) ShowCards();
            };
            Filter.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { _picker.IsVisible = false; e.Handled = true; }
                if (e.Key == Key.Enter && VisibleCards.Count > 0) { PickCard(VisibleCards[0]); e.Handled = true; }
            };
            var scroller = new ScrollViewer { Content = _cardList, MaxHeight = 200 };
            _picker.Children.Add(Filter);
            _picker.Children.Add(scroller);
            ThemeBinding.BindLength(_picker, "space.xs", gap => _picker.Spacing = gap);
            var pickerTile = ThemeVisuals.Tile(_picker);
            pickerTile.Bind(Visual.IsVisibleProperty, _picker.GetObservable(Visual.IsVisibleProperty));

            ThemeBinding.BindLength(_pending, "space.sm", gap => { _pending.ItemSpacing = gap; _pending.LineSpacing = gap; });
            global::Avalonia.Automation.AutomationProperties.SetName(_pending, "Waiting attachments");

            var tray = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4 };
            ThemeBinding.BindLength(tray, "space.xs", gap => tray.Spacing = gap);
            tray.Children.Add(pickerTile);
            tray.Children.Add(_chooser);
            tray.Children.Add(_pending);
            tray.Children.Add(_status);
            Tray = tray;

            _draft.PendingAttachments.CollectionChanged += OnPendingChanged;
            _draft.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(IChatAttachmentDraft.IsUploading) && !_draft.IsUploading && _status.Text?.StartsWith("Uploading", StringComparison.Ordinal) == true)
                    Dispatcher.UIThread.Post(() => _status.IsVisible = false);
            };
            DrawPending();
        }

        internal Button AttachButton { get; }

        internal Button? CardButton { get; }

        internal Button? FileButton { get; }

        internal TextBox Filter { get; }

        internal Control Tray { get; }

        internal bool ChooserOpen => _chooser.IsVisible;

        internal bool PickerOpen => _picker.IsVisible;

        internal string? StatusText => _status.IsVisible ? _status.Text : null;

        internal IReadOnlyList<CardChoice> VisibleCards { get; private set; } = [];

        /// <summary>Loads the cards and shows the picker.</summary>
        internal async Task OpenCardPickerAsync()
        {
            if (_owner.Services.Cards is not { } cards) return;
            _picker.IsVisible = true;
            _chooser.IsVisible = false;
            ShowStatus("Loading cards…");
            try
            {
                _cards = await cards.ListAsync(CancellationToken.None);
                _status.IsVisible = false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _cards = [];
                ShowStatus("Cards could not be loaded.");
            }

            ShowCards();
            Filter.Focus();
        }

        /// <summary>Adds a card to the draft and closes the picker.</summary>
        internal void PickCard(CardChoice card)
        {
            if (!_draft.Attach(new ChatAttachment("task", card.Id.ToString("D"), "{}") { Label = card.Title }))
                ShowStatus($"At most {IChatAttachmentDraft.MaxAttachments} attachments, each once.");
            _picker.IsVisible = false;
            Filter.Text = string.Empty;
        }

        /// <summary>Asks for a file and uploads it; the chip appears when the upload is done, and a send waits for it.</summary>
        internal async Task PickFileAsync()
        {
            if (_owner.Services.Blobs is not { } blobs) return;
            _chooser.IsVisible = false;
            PickedFile? file;
            try
            {
                file = await _owner.PickFile(AttachButton, _owner.Services.MaxUploadBytes);
            }
            catch (ChatAttachmentException ex)
            {
                ShowStatus(ex.Message);
                return;
            }

            if (file is null) return;
            if (file.Content.LongLength > _owner.Services.MaxUploadBytes)
            {
                ShowStatus("The file is larger than this server accepts.");
                return;
            }

            ShowStatus($"Uploading {file.Name} 0%");
            var progress = new Progress<long>(sent =>
                ShowStatus($"Uploading {file.Name} {(file.Content.Length == 0 ? 100 : sent * 100 / file.Content.Length)}%"));
            _draft.TrackUpload(UploadAsync());

            async Task<ChatAttachment?> UploadAsync()
            {
                try
                {
                    string hash = await blobs.UploadAsync(file.Content, progress, CancellationToken.None);
                    return new ChatAttachment("blob", hash, $$"""{"mediaType":"{{file.MediaType ?? "application/octet-stream"}}","size":{{file.Content.LongLength}}}""")
                    {
                        Label = file.Name,
                        MediaType = file.MediaType,
                    };
                }
                catch (ChatAttachmentException ex)
                {
                    Dispatcher.UIThread.Post(() => ShowStatus(ex.Message));
                    return null;
                }
            }
        }

        private void ShowStatus(string text)
        {
            _status.Text = text;
            _status.IsVisible = true;
        }

        private void ShowCards()
        {
            VisibleCards = CardChoices.Filter(_cards, Filter.Text);
            _cardList.ItemsSource = VisibleCards.Select(CardRow).ToList();
        }

        private Control CardRow(CardChoice card)
        {
            var chip = ChatAttachmentDisplay.Describe(new ChatAttachment("task", card.Id.ToString("D"), "{}") { Label = card.Title }) with { State = card.State };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (chip.StateHue >= 0)
            {
                var stripe = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(2) };
                ThemeBinding.BindBrush(stripe, Border.BackgroundProperty, $"color.hue.{chip.StateHue}");
                row.Children.Add(stripe);
            }

            row.Children.Add(new TextBlock { Text = card.Title, VerticalAlignment = VerticalAlignment.Center });
            if (chip.StateLabel is { } state) row.Children.Add(ThemeVisuals.Pill(state, "color.badge.system"));
            var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, Background = global::Avalonia.Media.Brushes.Transparent };
            global::Avalonia.Automation.AutomationProperties.SetName(button, "Card " + card.Title);
            button.Click += (_, _) => PickCard(card);
            return button;
        }

        private void OnPendingChanged(object? sender, NotifyCollectionChangedEventArgs e) => DrawPending();

        private void DrawPending()
        {
            _pending.Children.Clear();
            foreach (ChatAttachment attachment in _draft.PendingAttachments)
            {
                AttachmentChip chip = ChatAttachmentDisplay.Describe(attachment);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                var glyph = new TextBlock { Text = chip.Glyph, VerticalAlignment = VerticalAlignment.Center };
                ThemeBinding.BindBrush(glyph, TextBlock.ForegroundProperty, "color.text.accent");
                row.Children.Add(glyph);
                row.Children.Add(new TextBlock { Text = chip.Title, VerticalAlignment = VerticalAlignment.Center, FontWeight = global::Avalonia.Media.FontWeight.SemiBold });
                var remove = new Button { Content = "×", Padding = new Thickness(6, 0), Background = global::Avalonia.Media.Brushes.Transparent };
                global::Avalonia.Automation.AutomationProperties.SetName(remove, "Remove " + chip.Title);
                remove.Click += (_, _) => _draft.Detach(attachment);
                row.Children.Add(remove);
                var border = new Border { Child = row, BorderThickness = new Thickness(1), Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(6) };
                ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.background.surface");
                ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.accent.default");
                ThemeBinding.BindRadius(border, "radius.sm");
                ThemeBinding.BindPadding(border, "space.sm", "space.xs");
                _pending.Children.Add(border);
            }

            _pending.IsVisible = _pending.Children.Count > 0;
        }
    }
}

/// <summary>Media types the picker guesses from a file name. A hint only; the server sniffs the bytes.</summary>
public static class MediaTypes
{
    /// <summary>The media type for <paramref name="name"/>'s extension, or null when unknown.</summary>
    public static string? FromName(string name) => Path.GetExtension(name ?? string.Empty).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" or ".md" or ".log" => "text/plain",
        _ => null,
    };
}
