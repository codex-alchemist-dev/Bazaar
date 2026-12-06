using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Souls;

/// <summary>
/// The card that opens when the person clicks an author's avatar in a chat row: the Souls profile view (name, role, model badge, version history)
/// under the status line the row already shows (presence). PROPOSED, built on the OPEN row detail in docs/design/Bazaar.Windows.md; the trigger and
/// fields are noted in docs/design/41 section 4.9. The agent's schedule in its own time zone is not in the read-only profile route yet
/// (docs 27 and 09), so the card does not show one.
/// </summary>
public static class AuthorProfileCard
{
    /// <summary>Wires <paramref name="view"/> so a click on an avatar opens the card, loaded from <paramref name="client"/>.</summary>
    public static void Attach(ChatView view, HttpSoulProfileClient client)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(client);
        view.AuthorSelected += async (_, e) => await ShowAsync(e.Anchor, e.Line, client).ConfigureAwait(true);
    }

    /// <summary>Builds the card for a row; the profile fills in once it is read, or a short note says why it cannot.</summary>
    internal static async Task ShowAsync(Control anchor, ChatLine line, HttpSoulProfileClient client)
    {
        var body = new ContentControl { Content = Note("Loading profile") };
        var flyout = new Flyout { Content = Frame(line, body), Placement = PlacementMode.RightEdgeAlignedTop, ShowMode = FlyoutShowMode.Standard };
        flyout.ShowAt(anchor);
        body.Content = await LoadAsync(line, client).ConfigureAwait(true);
    }

    private static async Task<Control> LoadAsync(ChatLine line, HttpSoulProfileClient client)
    {
        try
        {
            AgentProfile? profile = await client.GetAsync(line.AuthorId).ConfigureAwait(true);
            return profile is null
                ? Fallback(line, "No profile to show for this member.")
                : new SoulProfileView { DataContext = new SoulProfileViewModel(profile.Profile, profile.Versions) };
        }
        catch (HttpRequestException)
        {
            return Fallback(line, "The profile could not be loaded.");
        }
    }

    /// <summary>What the row itself knows (name, role, model) when the profile route has nothing, with a note why.</summary>
    private static StackPanel Fallback(ChatLine line, string note)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Name = "CardName", Text = line.Author, FontWeight = FontWeight.SemiBold });
        if (line.HasRole) panel.Children.Add(Secondary("CardRole", line.Role!));
        if (line.HasModel) panel.Children.Add(Secondary("CardModel", line.Model!));
        panel.Children.Add(Note(note));
        return panel;
    }

    /// <summary>The status line (the presence label the row already shows) over <paramref name="body"/>, the profile.</summary>
    internal static Control Frame(ChatLine line, Control body)
    {
        var panel = new StackPanel { Spacing = 8, Width = 340 };
        if (line.HasPresence) panel.Children.Add(Secondary("CardStatus", "Status: " + line.Presence));
        panel.Children.Add(body);

        var frame = new Border { Child = panel, Padding = new Thickness(12), MaxHeight = 480 };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("Bazaar.brush.color.background.surface"));
        return frame;
    }

    private static TextBlock Secondary(string name, string text)
    {
        var block = new TextBlock { Name = name, Text = text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("Bazaar.brush.color.text.secondary"));
        return block;
    }

    private static TextBlock Note(string text)
    {
        var block = Secondary("CardNote", text);
        block.FontSize = 13;
        return block;
    }
}

/// <summary>Decorates the head's <see cref="IChatViewFactory"/> so every chat view it builds opens the author profile card on an avatar click.</summary>
public sealed class ProfileCardChatViewFactory(IChatViewFactory inner, HttpSoulProfileClient client) : IChatViewFactory
{
    /// <summary>Builds the decorator over the head's server endpoint; the bearer is the endpoint's credential, read on each request.</summary>
    public static ProfileCardChatViewFactory ForEndpoint(IChatViewFactory inner, ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new(inner, new HttpSoulProfileClient(endpoint.CreateHttpClient(), () => Task.FromResult(endpoint.Credential)));
    }

    /// <inheritdoc />
    public Control Create(IChatViewModel chat)
    {
        Control view = inner.Create(chat);
        if (view is ChatView chatView) AuthorProfileCard.Attach(chatView, client);
        return view;
    }
}
