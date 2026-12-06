using System.Globalization;
using System.Net;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Souls;
using Bazaar.Client.Souls.Tests.Theme;
using Bazaar.Client.Theme;
using Bazaar.Contracts.Wire.Codec;
using Cdax.Testing;

namespace Bazaar.Client.Souls.Tests;

public class AuthorProfileCardTests
{
    private static readonly Guid _agent = Guid.Parse("0196a6f0-0000-7000-8000-000000000301");
    private static readonly Guid _soul = Guid.Parse("0196a6f0-0000-7000-8000-000000000302");

    // The chat view binds to the concrete ChatViewModel, so the tests build a real one on a session that is never started.
    private sealed class NoSocket : IWireTransportFactory
    {
        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("no socket in this test");
    }

    private static ChatViewModel NewChat()
    {
        var codec = new JsonWireCodec();
        var client = new WireClient(new NoSocket(), codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        return new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", Guid.NewGuid(), "me"), timeline));
    }

    private sealed class Handler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static HttpSoulProfileClient Client(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://server.test/") }, () => Task.FromResult<string?>("tok"));

    private static string ProfileJson() =>
        $$"""{"soul_id":"{{_soul}}","name":"Charles","role":"Architect","model_badge":"Sonnet 5.5","versions":[{"version":1,"parent_version":null,"charter_sha256":"aa","preferences_json":"{}","content_sha256":"bbbbbbbbbbbbbbbb","author":"owner","reason":"first","decision_ref":null,"created_at":"2026-11-22T00:00:00+00:00"}]}""";

    private static (Window Window, ChatView View) Show(ChatViewModel chat)
    {
        ThemeLoadResult loaded = ThemeValidator.Validate(ThemeFixtures.Read("light.theme.json"));
        Assert.True(loaded.IsValid);
        var view = (ChatView)ChatViewFactory.Instance.Create(chat);
        var window = new Window { Width = 520, Height = 520, Content = view };
        window.Resources.MergedDictionaries.Add(ThemeResources(loaded.Definition!));
        window.Show();
        return (window, view);
    }

    /// <summary>
    /// The same keys and types <see cref="AvaloniaThemeGenerator"/> writes as XAML, built in code because
    /// Avalonia 12 has no runtime XAML parser in this build.
    /// </summary>
    private static ResourceDictionary ThemeResources(ThemeDefinition theme)
    {
        var dictionary = new ResourceDictionary();
        foreach (TokenSpec spec in ThemeTokens.Required)
        {
            string value = theme.Tokens[spec.Name];
            string key = "Bazaar." + spec.Name;
            switch (spec.Kind)
            {
                case TokenKind.Colour:
                    var color = Color.Parse(value);
                    dictionary[key] = color;
                    dictionary["Bazaar.brush." + spec.Name] = new SolidColorBrush(color);
                    break;
                case TokenKind.FontFamily:
                    dictionary[key] = new FontFamily(value);
                    break;
                case TokenKind.Length:
                    dictionary[key] = double.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case TokenKind.Flag:
                    dictionary[key] = bool.Parse(value);
                    break;
            }
        }

        return dictionary;
    }

    private static ChatLine Row() =>
        new(1, _agent, "Charles [agent]", "09:14", "Reviewing the diff now.", false, false)
        {
            Role = "Architect",
            Model = "Sonnet 5.5",
            Presence = "reviewing",
        };

    private static async Task Settle()
    {
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }

    private static void Click(Window window, Control target)
    {
        var centre = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task Clicking_an_avatar_raises_the_event_and_opens_the_card_with_the_profile_fields()
    {
        var chat = NewChat();
        chat.Lines.Add(Row());
        var handler = new Handler(HttpStatusCode.OK, ProfileJson());
        var (window, view) = Show(chat);
        AuthorProfileCard.Attach(view, Client(handler));
        AuthorSelectedEventArgs? raised = null;
        view.AuthorSelected += (_, e) => raised = e;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Click(window, window.GetVisualDescendants().OfType<ChatAvatar>().Single());
        await Settle();

        Assert.NotNull(raised);
        Assert.Equal(_agent, raised!.Line.AuthorId);
        Assert.Equal($"/agents/{_agent}/profile", handler.Paths.Single());
        Assert.True(Shown(window, "Charles"));
        Assert.True(Shown(window, "Architect"));
        Assert.True(Shown(window, "Sonnet 5.5"));
        Assert.True(Shown(window, "Status: reviewing"));
        Assert.True(Shown(window, "v1"));

        string? dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            using var frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(dir, "chat-avatar-profile-card.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    [AvaloniaFact]
    public async Task A_member_without_a_profile_shows_the_row_fields_and_a_note()
    {
        var chat = NewChat();
        chat.Lines.Add(Row());
        var (window, view) = Show(chat);
        AuthorProfileCard.Attach(view, Client(new Handler(HttpStatusCode.NotFound, "")));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Click(window, window.GetVisualDescendants().OfType<ChatAvatar>().Single());
        await Settle();

        Assert.True(Shown(window, "Charles [agent]"));
        Assert.True(Shown(window, "Architect"));
        Assert.True(Shown(window, "No profile to show for this member."));
    }

    private static bool Shown(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible);
}
