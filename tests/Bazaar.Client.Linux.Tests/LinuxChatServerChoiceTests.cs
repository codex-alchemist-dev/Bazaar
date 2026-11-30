using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Linux.Tests;

public sealed class LinuxChatServerChoiceTests : IDisposable
{
    private static readonly Guid _default = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-linux-choice-" + Guid.NewGuid().ToString("N"));
    private readonly ServerEndpoint _endpoint = new(new Uri("http://127.0.0.1:9000/"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private LinuxPaths Paths => new(_dir);

    [Fact]
    public async Task With_a_stored_session_and_no_flag_the_server_default_gc_opens()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new ClientSession("stored-token", "refresh", DateTimeOffset.UtcNow.AddHours(1)), TestContext.Current.CancellationToken);
        var asked = new List<Guid?>();

        var settings = LinuxChatSettings.Resolve(
            [],
            _ => null,
            Paths,
            store,
            () => _endpoint,
            TimeProvider.System,
            _ => Task.FromResult(false),
            (server, token, remembered) =>
            {
                asked.Add(remembered);
                Assert.Equal("stored-token", token);
                return _default;
            });

        Assert.Equal(_default, settings?.GcId);
        Assert.Equal("stored-token", settings?.Token);
        Assert.Equal([(Guid?)null], asked);
        Assert.Equal(_default, LastGcStore.Load(Paths.LastGcFile)?.GcId);
    }
}
