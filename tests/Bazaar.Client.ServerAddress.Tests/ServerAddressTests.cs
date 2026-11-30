using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.ServerAddress.Abstractions;

namespace Bazaar.Client.ServerAddress.Tests;

public sealed class ServerAddressTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-sa-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static Func<string, string?> Env(params (string, string)[] values) =>
        name => values.Where(v => v.Item1 == name).Select(v => v.Item2).FirstOrDefault();

    [Fact]
    public void Nothing_configured_resolves_to_nothing_and_no_refusal()
    {
        var resolution = ServerAddressStartup.Resolve(new ServerAddressFile(_dir), Env());

        Assert.Null(resolution.Setting);
        Assert.Null(resolution.Refusal);
    }

    [Fact]
    public void A_saved_loopback_address_round_trips_and_resolves()
    {
        var file = new ServerAddressFile(_dir);
        file.Save(new ServerAddressSetting("http://localhost:7390/"));

        var resolution = ServerAddressStartup.Resolve(file, Env());

        Assert.Equal("http://localhost:7390/", resolution.Setting?.Url);
        Assert.Null(resolution.Refusal);
    }

    [Fact]
    public void The_environment_wins_over_the_saved_file()
    {
        var file = new ServerAddressFile(_dir);
        file.Save(new ServerAddressSetting("http://localhost:1111/"));

        var resolution = ServerAddressStartup.Resolve(file, Env((ServerAddressStartup.UrlVariable, "http://localhost:2222/")));

        Assert.Equal("http://localhost:2222/", resolution.Setting?.Url);
    }

    [Theory]
    [InlineData("http://bazaar.example/")]
    [InlineData("https://bazaar.example/")]
    [InlineData("ftp://localhost/")]
    [InlineData("not a url")]
    public void An_unusable_address_is_refused_with_a_reason_and_not_replaced(string url)
    {
        var file = new ServerAddressFile(_dir);
        file.Save(new ServerAddressSetting("http://localhost:1111/"));

        var resolution = ServerAddressStartup.Resolve(file, Env((ServerAddressStartup.UrlVariable, url)));

        Assert.Null(resolution.Setting);
        Assert.False(string.IsNullOrWhiteSpace(resolution.Refusal));
    }

    [Fact]
    public void A_damaged_file_is_refused_with_a_reason()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, ServerAddressFile.FileName), "{ not json");

        var resolution = ServerAddressStartup.Resolve(new ServerAddressFile(_dir), Env());

        Assert.Null(resolution.Setting);
        Assert.Contains("client.json", resolution.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void The_file_never_holds_a_credential_field()
    {
        var file = new ServerAddressFile(_dir);
        file.Save(new ServerAddressSetting("http://localhost:7390/"));

        var text = File.ReadAllText(Path.Combine(_dir, ServerAddressFile.FileName));

        Assert.DoesNotContain("credential", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Saving_null_removes_the_saved_address()
    {
        var file = new ServerAddressFile(_dir);
        file.Save(new ServerAddressSetting("http://localhost:7390/"));
        file.Save(null);

        Assert.Null(file.Load());
    }

    [Fact]
    public void Apply_points_the_client_at_a_valid_address()
    {
        var before = ClientServer.Current;
        try
        {
            var applied = ServerAddressStartup.Apply(new ServerAddressFile(_dir), Env((ServerAddressStartup.UrlVariable, "http://localhost:7391/")), out var refusal);

            Assert.True(applied);
            Assert.Null(refusal);
            Assert.Equal(7391, ClientServer.Current.BaseAddress.Port);
        }
        finally
        {
            ClientServer.Use(before);
        }
    }

    [Fact]
    public void Apply_leaves_the_client_alone_when_the_address_is_refused()
    {
        var before = ClientServer.Current;

        var applied = ServerAddressStartup.Apply(new ServerAddressFile(_dir), Env((ServerAddressStartup.UrlVariable, "http://bazaar.example/")), out var refusal);

        Assert.False(applied);
        Assert.NotNull(refusal);
        Assert.Same(before, ClientServer.Current);
    }
}
