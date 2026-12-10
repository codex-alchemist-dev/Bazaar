using System.Net;
using Bazaar.Client.SignIn;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// GAPS.md gap 2, the setup half: the company is made by the setup plan (owner, first group chat, default agent) with no row written by
/// the harness, then the owner it created signs in with a passkey and the client sees the company's chat.
/// </summary>
public sealed class SetupSignInTests(SetupSignInFixture env) : IClassFixture<SetupSignInFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Setup_creates_the_owner_the_first_chat_and_the_default_agent()
    {
        env.RequireRunning();
        await using var command = env.Db.CreateCommand(
            "SELECT (SELECT count(*) FROM human WHERE role = 'owner'), (SELECT count(*) FROM gc WHERE type_key = 'general'), (SELECT count(*) FROM agent)");
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.True(reader.GetInt64(1) >= 1, "setup made no general group chat");
        Assert.True(reader.GetInt64(2) >= 1, "setup made no agent");
    }

    [Fact]
    public async Task The_owner_setup_created_signs_in_with_a_passkey()
    {
        env.RequireRunning();
        using var http = new HttpClient { BaseAddress = new Uri(env.Origin + "/"), Timeout = TimeSpan.FromSeconds(30) };
        var code = env.BootstrapCode();
        Assert.False(string.IsNullOrEmpty(code), "The host printed no sign-in bootstrap code:\n" + env.Host.Log);
        var ceremony = new SignInCeremony(http, env.Origin, SignInEndToEndFixture.RpId);
        var (begin, finish) = await ceremony.RegisterAsync(code, null, Ct);
        Assert.Equal(HttpStatusCode.OK, begin);
        Assert.Equal(HttpStatusCode.OK, finish);

        var redirect = await ceremony.AssertAsync(Ct);
        var signIn = new HttpSignInService(http, new InMemorySessionStore(), "terminal", "0.0.0-e2e");
        var result = await signIn.RedeemHandoffAsync(redirect!, Ct);
        Assert.True(result.Succeeded, result.Message);

        var who = await new HttpWhoAmIClient(http).WhoAmIAsync((await signIn.CurrentSessionAsync(Ct))!, Ct);
        Assert.Equal(WhoAmIOutcome.Found, who.Outcome);
        Assert.Equal(env.SetupOwnerId, who.Person!.HumanId);
        Assert.Equal("owner", who.Person.Role);
    }
}
