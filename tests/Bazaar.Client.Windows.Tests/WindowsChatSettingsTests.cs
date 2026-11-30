using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Windows.Tests;

public sealed class WindowsChatSettingsTests : IDisposable
{
    private static readonly Guid _gcA = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid _gcB = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-windows-chat-" + Guid.NewGuid().ToString("N"));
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

    private ChatConnectionSettings? Resolve(string[] args, Dictionary<string, string> env, ISessionStore store, Func<Uri, string, Guid?, Guid?>? chooser) =>
        WindowsChatSettings.Resolve(args, name => env.GetValueOrDefault(name), store, () => _endpoint, LastGc, TimeProvider.System, chooser);

    [Fact]
    public async Task With_no_environment_the_stored_session_connects_the_chat()
    {
        var store = await SignedIn();

        var settings = Resolve([], [], store, (_, token, _) => token == "stored-token" ? _gcA : null);

        Assert.Equal(_gcA, settings?.GcId);
        Assert.Equal("stored-token", settings?.Token);
        Assert.Equal(new Uri("ws://127.0.0.1:9000/ws"), settings?.Server);
    }

    [Fact]
    public async Task The_environment_still_wins_over_the_stored_session()
    {
        var store = await SignedIn();
        var env = new Dictionary<string, string>
        {
            [ChatConnectionSettings.ServerVariable] = "ws://dev.example/ws",
            [ChatConnectionSettings.GcVariable] = _gcA.ToString(),
            [ChatConnectionSettings.TokenVariable] = "env-token",
        };

        var settings = Resolve([], env, store, (_, _, _) => throw new InvalidOperationException("not asked"));

        Assert.Equal(_gcA, settings?.GcId);
        Assert.Equal("env-token", settings?.Token);
    }

    [Fact]
    public async Task Dev_gc_names_the_chat_for_this_run_and_is_remembered()
    {
        var store = await SignedIn();

        var settings = Resolve([ChatSettingsResolver.DevGcFlag, _gcB.ToString()], [], store, (_, _, _) => throw new InvalidOperationException("not asked"));

        Assert.Equal(_gcB, settings?.GcId);
        Assert.Equal(_gcB, LastGcStore.Load(LastGc)?.GcId);
    }

    [Fact]
    public void Without_a_session_there_is_no_chat()
    {
        Assert.Null(Resolve([], [], new InMemorySessionStore(), (_, _, _) => throw new InvalidOperationException("not asked")));
    }

    [Fact]
    public async Task A_remembered_gc_on_another_server_is_not_used()
    {
        var store = await SignedIn();
        LastGcStore.Save(LastGc, new LastGcStore.Entry(_gcB, "wss://other.example/ws"));
        Guid? handed = Guid.NewGuid();

        var settings = Resolve([], [], store, (_, _, remembered) =>
        {
            handed = remembered;
            return _gcA;
        });

        Assert.Null(handed);
        Assert.Equal(_gcA, settings?.GcId);
    }
}
