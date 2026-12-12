using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.SignIn;
using Bazaar.Client.SignIn.Avalonia;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// GAPS.md row 4: the Avalonia sign-in screen (<see cref="SignInView"/> over <see cref="SignInViewModel"/> and the shipped
/// <see cref="HttpSignInService"/>) driven by its own controls against the real host, then sign-out. This host runs the development
/// authenticator for the wire, so a session token reaching the chat is proven in the EndToEnd tests instead (real passkey, real tokens). The passkey check is the host's development verifier here; the real passkey ceremony is in the EndToEnd tests.
/// </summary>
public sealed class SignInScreenAgainstRealServerTests(RealServerFixture server) : IClassFixture<RealServerFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(60);

    private sealed class NoLauncher : IUrlLauncher
    {
        public Task<bool> OpenAsync(Uri address, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

    [AvaloniaFact]
    public async Task The_screen_signs_in_with_the_pasted_code_and_signs_out()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        using var http = new HttpClient { BaseAddress = server.HttpUri };
        var store = new InMemorySessionStore();
        var service = new HttpSignInService(http, store, "linux", "e2e");
        var model = new SignInViewModel(service, new NoLauncher());
        var window = new Window { Content = SignInView.Create(model), Width = 600, Height = 400 };
        window.Show();
        await model.StartAsync();

        Assert.Equal(SignInPhase.SignedOut, model.Phase);
        Assert.True(Find<Button>(window, SignInView.Ids.OpenPage).IsVisible);
        Assert.True(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);

        var code = HandoffCode.TryRead(await GetHandoffRedirectAsync(http));
        Assert.NotNull(code);
        Find<TextBox>(window, SignInView.Ids.Code).Text = code;
        model.SubmitCodeCommand.Execute(null);
        await WaitForAsync(() => model.Phase == SignInPhase.SignedIn, () => $"Not signed in: {model.Phase} {model.Message}\nHost output:\n{server.HostOutput}");

        Assert.Equal("You are signed in.", Find<TextBlock>(window, SignInView.Ids.Message).Text);
        Assert.True(Find<Button>(window, SignInView.Ids.SignOut).IsVisible);
        var session = await service.CurrentSessionAsync(_ct);
        Assert.NotNull(session);
        var who = await new HttpWhoAmIClient(http).WhoAmIAsync(session, _ct);
        Assert.Equal(server.OwnerId, who.Person!.HumanId);

        // Signing out through the screen returns it to the code box.
        model.SignOutCommand.Execute(null);
        await WaitForAsync(() => model.Phase == SignInPhase.SignedOut, () => "Sign out did not return the screen to the code box.");
        Assert.True(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);
    }

    [AvaloniaFact]
    public async Task A_launch_address_from_the_sign_in_page_signs_the_screen_in_with_no_paste()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        using var http = new HttpClient { BaseAddress = server.HttpUri };
        var model = new SignInViewModel(new HttpSignInService(http, new InMemorySessionStore(), "linux", "e2e"), new NoLauncher());
        var window = new Window { Content = SignInView.Create(model), Width = 600, Height = 400 };
        window.Show();
        await model.StartAsync();

        await model.AcceptLaunchAddressAsync(await GetHandoffRedirectAsync(http));

        Assert.Equal(SignInPhase.SignedIn, model.Phase);
        Assert.False(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);
    }

    [AvaloniaFact]
    public async Task A_wrong_code_leaves_the_screen_signed_out_with_the_servers_reason()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        using var http = new HttpClient { BaseAddress = server.HttpUri };
        var model = new SignInViewModel(new HttpSignInService(http, new InMemorySessionStore(), "linux", "e2e"), new NoLauncher());
        var window = new Window { Content = SignInView.Create(model), Width = 600, Height = 400 };
        window.Show();
        await model.StartAsync();

        model.CodeText = "not-a-real-code";
        model.SubmitCodeCommand.Execute(null);
        await WaitForAsync(() => model.Phase == SignInPhase.SignedOut && model.Message != "Signing in.", () => $"Phase {model.Phase}: {model.Message}");

        Assert.NotEqual("You are signed in.", Find<TextBlock>(window, SignInView.Ids.Message).Text);
        Assert.True(Find<TextBox>(window, SignInView.Ids.Code).IsVisible);
    }

    private async Task<string> GetHandoffRedirectAsync(HttpClient http)
    {
        var origin = server.HttpUri.GetLeftPart(UriPartial.Authority);
        using var challengeRequest = new HttpRequestMessage(HttpMethod.Post, "signin/challenge") { Content = Json("{}") };
        challengeRequest.Headers.Add("Origin", origin);
        using var challengeReply = await http.SendAsync(challengeRequest, _ct);
        Assert.True(challengeReply.StatusCode == HttpStatusCode.OK, $"challenge answered {(int)challengeReply.StatusCode}\nHost output:\n{server.HostOutput}");
        var challengeId = (await challengeReply.Content.ReadFromJsonAsync<JsonElement>(_ct)).GetProperty("id").GetString();

        var payload = JsonSerializer.Serialize(new { challengeId, assertion = server.Token, audience = "native" });
        using var assertRequest = new HttpRequestMessage(HttpMethod.Post, "signin/assert?audience=native") { Content = Json(payload) };
        assertRequest.Headers.Add("Origin", origin);
        using var reply = await http.SendAsync(assertRequest, _ct);
        var body = await reply.Content.ReadAsStringAsync(_ct);
        Assert.True(reply.StatusCode == HttpStatusCode.OK, $"assert answered {(int)reply.StatusCode}: {body}\nHost output:\n{server.HostOutput}");
        return JsonElement.Parse(body).GetProperty("redirect").GetString()!;
    }

    private static async Task WaitForAsync(Func<bool> condition, Func<string> failure)
    {
        var deadline = DateTime.UtcNow + _patience;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail(failure());
    }

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");
}
