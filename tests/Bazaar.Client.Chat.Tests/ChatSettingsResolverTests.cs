using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Chat.Tests;

public sealed class ChatSettingsResolverTests : IDisposable
{
    private static readonly Guid _gcA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _gcB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-chat-resolver-" + Guid.NewGuid().ToString("N"));
    private readonly ServerEndpoint _endpoint = new(new Uri("http://127.0.0.1:9000/"));

    private string LastGc => Path.Combine(_dir, "last-gc.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static async Task<InMemorySessionStore> SignedIn()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new ClientSession("stored-token", "refresh", DateTimeOffset.UtcNow.AddHours(1)), Ct);
        return store;
    }

    private static Task<bool> NoRefresh(ISessionStore _) => Task.FromResult(false);

    private ChatConnectionSettings? Resolve(
        string[] args,
        Dictionary<string, string> env,
        ISessionStore store,
        Func<Uri, string, Guid?, Guid?>? chooser = null,
        ServerEndpoint? endpoint = null) =>
        ChatSettingsResolver.Resolve(args, name => env.GetValueOrDefault(name), LastGc, store, () => endpoint ?? _endpoint, TimeProvider.System, NoRefresh, chooser);

    [Fact]
    public async Task A_stored_session_connects_to_the_group_chat_the_server_picks()
    {
        var store = await SignedIn();
        var seen = new List<(Uri Server, string Token, Guid? Remembered)>();

        var settings = Resolve([], [], store, (server, token, remembered) =>
        {
            seen.Add((server, token, remembered));
            return _gcA;
        });

        Assert.Equal(_gcA, settings?.GcId);
        Assert.Equal("stored-token", settings?.Token);
        Assert.Equal(new Uri("ws://127.0.0.1:9000/ws"), settings?.Server);
        Assert.Equal("you", settings?.Name);
        Assert.Equal([(new Uri("ws://127.0.0.1:9000/ws"), "stored-token", (Guid?)null)], seen);
        Assert.Equal(_gcA, LastGcStore.Load(LastGc)?.GcId);
    }

    [Fact]
    public async Task The_remembered_gc_is_handed_to_the_server_choice()
    {
        var store = await SignedIn();
        LastGcStore.Save(LastGc, new LastGcStore.Entry(_gcB, "ws://127.0.0.1:9000/ws"));
        Guid? handed = null;

        var settings = Resolve([], [], store, (_, _, remembered) =>
        {
            handed = remembered;
            return remembered;
        });

        Assert.Equal(_gcB, handed);
        Assert.Equal(_gcB, settings?.GcId);
    }

    [Fact]
    public async Task Dev_gc_replaces_the_environment_gc_when_a_dev_server_is_named()
    {
        var store = await SignedIn();
        var env = new Dictionary<string, string>
        {
            [ChatConnectionSettings.ServerVariable] = "ws://dev.example/ws",
            [ChatConnectionSettings.GcVariable] = _gcA.ToString(),
            [ChatConnectionSettings.TokenVariable] = "env-token",
        };

        var settings = Resolve([ChatSettingsResolver.DevGcFlag, _gcB.ToString()], env, store);

        Assert.Equal(_gcB, settings?.GcId);
        Assert.Equal("env-token", settings?.Token);
        Assert.Equal("dev.example", settings?.Server.Host);
    }

    [Fact]
    public async Task Dev_gc_without_a_dev_server_does_not_call_the_server_choice()
    {
        var store = await SignedIn();

        var settings = Resolve([ChatSettingsResolver.DevGcFlag, _gcB.ToString()], [], store, (_, _, _) => throw new InvalidOperationException("not asked"));

        Assert.Equal(_gcB, settings?.GcId);
        Assert.Equal(_gcB, LastGcStore.Load(LastGc)?.GcId);
    }

    [Fact]
    public async Task No_group_chat_chosen_means_no_chat()
    {
        var store = await SignedIn();

        Assert.Null(Resolve([], [], store, (_, _, _) => null));
        Assert.Null(LastGcStore.Load(LastGc));
    }

    [Fact]
    public void No_session_means_no_server_call_and_no_chat()
    {
        var settings = Resolve([], [], new InMemorySessionStore(), (_, _, _) => throw new InvalidOperationException("not asked"));

        Assert.Null(settings);
    }

    [Fact]
    public async Task A_refused_endpoint_means_no_chat_and_no_server_call()
    {
        var store = await SignedIn();

        var settings = Resolve([], [], store, (_, _, _) => throw new InvalidOperationException("not asked"), new ServerEndpoint(new Uri("http://example.com/")));

        Assert.Null(settings);
    }

    [Fact]
    public void A_bad_dev_gc_value_is_an_error()
    {
        Assert.Throws<ArgumentException>(() => ChatSettingsResolver.DevGc(["--dev-gc", "nope"]));
    }

    [Fact]
    public void A_chat_for_one_group_chat_needs_an_endpoint_and_a_token()
    {
        var server = ChatSettingsResolver.ForGroupChat(_gcA, _endpoint, "token", "Ada");

        Assert.Equal(_gcA, server?.GcId);
        Assert.Equal("Ada", server?.Name);
        Assert.Equal(new Uri("ws://127.0.0.1:9000/ws"), server?.Server);
        Assert.Null(ChatSettingsResolver.ForGroupChat(_gcA, null, "token"));
        Assert.Null(ChatSettingsResolver.ForGroupChat(_gcA, _endpoint, " "));
        Assert.Null(ChatSettingsResolver.ForGroupChat(_gcA, new ServerEndpoint(new Uri("http://example.com/")), "token"));
    }
}
