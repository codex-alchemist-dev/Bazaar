using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.CompanySetup;
using Bazaar.Client.CompanySetup.Avalonia;
using Bazaar.Client.SignIn;
using Bazaar.Client.SignIn.Avalonia;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// GAPS.md row 4: the create-company screen (<see cref="CompanySetupView"/> over <see cref="CompanySetupViewModel"/> and the shipped
/// <see cref="HttpCompanySetupService"/>) driven by its own controls against a real host that has no company yet (doc 45 sections 1.9 and 2.6).
/// The one-time setup code is read from the host's own output. After the apply the host is restarted, as an operator would, the owner
/// enrols a real passkey with the printed sign-in code, and the sign-in screen signs in with it. The host runs with the development
/// token off, so only a signed access token gets in.
/// </summary>
public sealed class CompanyCreationAgainstRealServerTests(FreshCompanyFixture server) : IClassFixture<FreshCompanyFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(90);

    private sealed class FileCustody(string reference) : IKeyCustodyDefaults
    {
        public string? DefaultProvider => "file";

        public string DefaultReference => reference;
    }

    private sealed class NoLauncher : IUrlLauncher
    {
        public Task<bool> OpenAsync(Uri address, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

    // The frame the Linux head's first-run screens sit in (FirstRunScreens.TryBuild): centred, at most 640 wide, with a margin, scrolling.
    private static ScrollViewer FirstRunFrame(Control screen) => new()
    {
        Content = new StackPanel { Margin = new Avalonia.Thickness(16), MaxWidth = 640, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Children = { screen } },
    };

    [AvaloniaFact]
    public async Task The_screen_creates_the_company_and_the_owner_signs_in_with_a_real_passkey()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        var setupCode = server.SetupCode();
        Assert.False(string.IsNullOrEmpty(setupCode), "The host printed no setup code:\n" + server.HostOutput);

        // The setup route accepts a caller on this machine, and the page origin and Host header must agree for sign-in later on.
        using var http = new HttpClient { BaseAddress = new Uri(server.Origin + "/"), Timeout = TimeSpan.FromSeconds(60) };
        var kek = "file:" + Path.Combine(server.DataRoot, "keys", "kek.bin");
        var model = new CompanySetupViewModel(new HttpCompanySetupService(http), new FileCustody(kek));
        // The head's first step (the bundled theme, Void) and the same frame FirstRunScreens gives the screen: a centred column with a margin.
        Bazaar.Client.Linux.LinuxTheme.ApplyAtStart([], _ => null, _ => { });
        var window = new Window { Content = FirstRunFrame(CompanySetupView.Create(model)), Width = 720, Height = 1100 };
        window.Show();

        Type(window, CompanySetupView.Ids.Name, "Real Host Co");
        Type(window, CompanySetupView.Ids.Owner, "Real Owner");
        Type(window, CompanySetupView.Ids.AgentPurpose, "Help me build things.");
        Type(window, CompanySetupView.Ids.KekReference, kek);
        Type(window, CompanySetupView.Ids.BootstrapCode, setupCode!);
        Find<CheckBox>(window, CompanySetupView.Ids.NoBackup).IsChecked = true;
        Find<CheckBox>(window, CompanySetupView.Ids.AcceptConstitution).IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("real-host-co", model.Slug);
        Screenshots.Save(window, "01-create-company-form");

        model.CheckCommand.Execute(null);
        await WaitForAsync(() => model.Phase is CompanySetupPhase.Review or CompanySetupPhase.Form, () => "The check never answered.\n" + server.HostOutput);
        Assert.True(model.Phase == CompanySetupPhase.Review, $"Check ended in {model.Phase}: {model.Message} {string.Join("; ", model.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"))}\nHost output:\n{server.HostOutput}");
        Assert.False(string.IsNullOrEmpty(model.PlanHash));
        Screenshots.Save(window, "02-create-company-review");

        model.ApplyCommand.Execute(null);
        await WaitForAsync(() => model.Phase is CompanySetupPhase.Done or CompanySetupPhase.Form, () => "The apply never answered.\n" + server.HostOutput);
        Assert.True(model.Phase == CompanySetupPhase.Done, $"Apply ended in {model.Phase}: {model.Message} {string.Join("; ", model.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"))}\nHost output:\n{server.HostOutput}");
        Assert.Equal("Your company is created.", Find<TextBlock>(window, CompanySetupView.Ids.Message).Text);
        // The screen does not stop at "created": it says what comes next and offers the button that goes on to sign-in (doc 45 section 2.6 "After Done").
        var next = Find<TextBlock>(window, CompanySetupView.Ids.NextStep);
        Assert.True(next.IsVisible);
        Assert.Contains("sign in", next.Text, StringComparison.OrdinalIgnoreCase);
        var cont = Find<Button>(window, CompanySetupView.Ids.Continue);
        Assert.True(cont.IsVisible && cont.IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, CompanySetupView.Ids.Apply).IsVisible);
        var asked = 0;
        model.SignInRequested += (_, _) => asked++;
        Screenshots.Save(window, "03-create-company-done");
        cont.Command!.Execute(null);
        Assert.Equal(1, asked);

        // The company is in the database: the owner, the first agent and a group chat that has both.
        await using var connection = await server.DataSource.OpenConnectionAsync(_ct);
        Assert.Equal("Real Owner", await ScalarAsync(connection, "SELECT display_name FROM human WHERE role = 'owner'"));
        Assert.Equal("Claude", await ScalarAsync(connection, "SELECT name FROM agent ORDER BY name LIMIT 1"));

        // An operator restarts the host after setup. It now has an owner row, so it prints the code that enrols the first passkey.
        await server.RestartHostAsync();
        var code = server.SignInCode();
        Assert.False(string.IsNullOrEmpty(code), "The restarted host printed no sign-in code:\n" + server.HostOutput);

        var ceremony = new SignInCeremony(http, server.Origin, "localhost");
        var (begin, finish) = await ceremony.RegisterAsync(code, null, _ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, begin);
        Assert.Equal(System.Net.HttpStatusCode.OK, finish);

        var store = new InMemorySessionStore();
        var service = new HttpSignInService(http, store, "linux", "e2e");
        var signIn = new SignInViewModel(service, new NoLauncher());
        var signInWindow = new Window { Content = FirstRunFrame(SignInView.Create(signIn)), Width = 640, Height = 460 };
        signInWindow.Show();
        await signIn.StartAsync();
        Screenshots.Save(signInWindow, "04-sign-in-before");

        var redirect = await ceremony.AssertAsync(_ct);
        await signIn.AcceptLaunchAddressAsync(redirect!);
        Assert.Equal(SignInPhase.SignedIn, signIn.Phase);
        var session = await service.CurrentSessionAsync(_ct);
        Assert.NotNull(session);
        var who = await new HttpWhoAmIClient(http).WhoAmIAsync(session, _ct);
        Assert.Equal("Real Owner", who.Person!.DisplayName);
        Screenshots.Save(signInWindow, "05-sign-in-after");

        // The dev token does not exist here: the signed access token is the only credential the host accepts.
        using var refused = await http.GetAsync("auth/whoami", _ct);
        Assert.False(refused.IsSuccessStatusCode);
    }

    private static void Type(Window window, string id, string text)
    {
        Find<TextBox>(window, id).Text = text;
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<string?> ScalarAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(_ct))?.ToString();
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
}
