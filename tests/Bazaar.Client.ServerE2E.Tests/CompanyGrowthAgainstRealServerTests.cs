using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Approvals;
using Bazaar.Client.CompanyGrowth;
using Bazaar.Client.CompanyGrowth.Avalonia;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Org;
using Bazaar.Client.TalentPool;
using Bazaar.Client.TalentPool.Http;
using Bazaar.Contracts.Panes;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// A fresh company whose host serves the tool-grant routes the way a team install does: no environment switch, only the file the team setup
/// step writes (<c>config/intake.json</c>, doc 45 section 1.15a), so the host's own configuration must read it as the module switch.
/// </summary>
public sealed class GrowthCompanyFixture : FreshCompanyFixture
{
    protected override void PrepareDataRoot(string dataRoot)
    {
        var path = Bazaar.Server.Setup.Team.IntakeHostConfig.PathFor(dataRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Bazaar.Server.Setup.Team.IntakeHostConfig.RenderGrantRoutesOnly());
    }
}

/// <summary>
/// Doc 45 section 1.15b, Client screens (PROPOSED), driven against a real host: the owner signs in with a real passkey on a company the
/// create-company flow made, opens the Company growth pane in the Linux head, hires an agent and opens a chat with it. A second pane,
/// built with a signing gate and a software approval key enrolled for the owner, takes a hire that asks for tools through the tool grant
/// card: the 202, the card, a fresh biometric, the device-signed grant the host verifies, and the repeated hire. The windows are saved as
/// PNGs and a blank pane fails the test.
/// </summary>
public sealed class CompanyGrowthAgainstRealServerTests(GrowthCompanyFixture server) : IClassFixture<GrowthCompanyFixture>
{
    private const string _model = "freellmapi:fake/e2e-model";
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_owner_hires_an_agent_opens_a_chat_and_signs_a_tool_grant_from_the_screens()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Growth Co", "Growth Owner", _ct);
        using var _ = http;

        // A hired agent onboards only on shift (doc 06). The shipped default is Mon-Fri 09:00-17:00, so the run does not depend on the day it runs.
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            await ExecAsync("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-growth') ON CONFLICT DO NOTHING", key, System.Text.Json.JsonSerializer.Serialize(json));
        }

        var state = Path.Combine(Path.GetTempPath(), "bazaar-growth-e2e-" + Guid.NewGuid().ToString("N"));
        var previousUrl = Environment.GetEnvironmentVariable("BAZAAR_SERVER_URL");
        var previousEndpoint = ClientServer.Current;
        Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", server.Origin + "/");
        ClientServer.Use(new ServerEndpoint(new Uri(server.Origin + "/")));
        ClientCredential.Use(() => token);
        var log = new List<string>();
        LinuxHead? head = null;
        try
        {
            LinuxTheme.ApplyAtStart([], _ => null, log.Add);
            var updates = UpdateHost.Create(_ => null, state, _ => { }, TimeProvider.System, action => action());
            head = LinuxHead.Create(new LinuxHeadOptions(null, new LinuxPaths(state), [], updates, state, "e2e", log.Add));
            head.Window.Width = 1100;
            head.Window.Height = 1100;
            head.Window.Show();

            // The two palette commands are in the loaded modules' commands, and open the pane.
            Assert.Contains(head.Loaded.Commands, c => c.Id == CompanyGrowthPaneModule.AddAgentCommandId);
            Assert.Contains(head.Loaded.Commands, c => c.Id == CompanyGrowthPaneModule.OpenChatCommandId);
            await head.ShowAsync(PaneKinds.CompanyGrowth, _ct);
            Dispatcher.UIThread.RunJobs();
            Screenshots.Save(head.Window, "20-growth-empty-forms");

            // Hire with no tools: 201, the notice names the agent.
            Type(head.Window, "AgentName", "Ada");
            Type(head.Window, "AgentPrompt", "You review code carefully and answer briefly.");
            Type(head.Window, "AgentRole", "Reviewer");
            Type(head.Window, "AgentModels", _model);
            Click(head.Window, "HireButton");
            await WaitForAsync(() => TextOf(head.Window, "AddNotice").Contains("Ada is hired", StringComparison.Ordinal), () => Failure("The hire notice never appeared.", head.Window, log));
            var agentId = (Guid)(await ScalarAsync("SELECT agent_id FROM agent WHERE name = 'Ada'"))!;
            Assert.Equal("Reviewer", (string?)await ScalarAsync("SELECT role FROM agent WHERE agent_id = $1", agentId));
            Screenshots.Save(head.Window, "21-growth-ada-hired");

            // A hire that asks for tools on a head with no signing gate stops at a plain notice and makes no agent.
            Assert.Equal("", Find<TextBox>(head.Window, "AgentName")!.Text ?? "");
            Type(head.Window, "AgentName", "Mallory");
            Type(head.Window, "AgentPrompt", "You review code carefully and answer briefly.");
            Type(head.Window, "AgentTools", "read");
            Click(head.Window, "HireButton");
            await WaitForAsync(() => TextOf(head.Window, "AddNotice").Contains("cannot sign", StringComparison.Ordinal), () => Failure("The no-signing-device notice never appeared.", head.Window, log));
            Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM agent WHERE name = 'Mallory'"));
            Screenshots.Save(head.Window, "22-growth-no-signing-device");

            // Open a project chat with the new agent, picked from the list, then a direct chat.
            await WaitForAsync(() => Find<CheckBox>(head.Window, "Pick-" + agentId.ToString("D")) is not null, () => Failure("The agent never showed in the chat's agent list.", head.Window, log));
            Type(head.Window, "ChatTitle", "Launch plan");
            Find<CheckBox>(head.Window, "Pick-" + agentId.ToString("D"))!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Click(head.Window, "OpenChatButton");
            await WaitForAsync(() => TextOf(head.Window, "ChatNotice").Contains("Chat opened", StringComparison.Ordinal), () => Failure("The chat notice never appeared.", head.Window, log));
            var gc = (Guid)(await ScalarAsync("SELECT gc_id FROM gc WHERE title = 'Launch plan'"))!;
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM gc_member WHERE gc_id = $1 AND principal_id = $2", gc, agentId));
            Screenshots.Save(head.Window, "23-growth-chat-opened");

            // The tool grant path, on a pane built with a signing gate: a software approval key enrolled for the owner (doc 32 section 5a).
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var owner = (Guid)(await ScalarAsync("SELECT id FROM human WHERE role = 'owner'"))!;
            var device = Guid.CreateVersion7();
            await ExecAsync("INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'e2e software key', 'linux')", device, owner);
            await ExecAsync("INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES ($1, $2, $3, $4)", Guid.CreateVersion7(), owner, device, key.ExportSubjectPublicKeyInfo());
            var endpoint = new ServerEndpoint(new Uri(server.Origin + "/"), token);
            var grants = HttpToolGrantClient.Create(endpoint);
            var gate = new ToolGrantGate(new SoftwareBiometric(), new SoftwareSigner(device.ToString("D"), key), grants, owner);
            var model = new CompanyGrowthViewModel(HttpCompanyGrowthClient.Create(endpoint), grants, gate, HttpOrgSource.Create(endpoint));
            var pane = new CompanyGrowthPaneViewModel(new PaneDescriptor(PaneKinds.CompanyGrowth, "Add agent or chat", "", System.Text.Json.JsonElement.Parse("{}")), model);
            var window = new Window { Content = CompanyGrowthPaneView.Create(pane), Width = 1100, Height = 1100 };
            window.Show();
            Type(window, "AgentName", "Grace");
            Type(window, "AgentPrompt", "You write small, tested changes.");
            Type(window, "AgentTools", "read");
            Type(window, "AgentModels", _model);
            Click(window, "HireButton");
            await WaitForAsync(() => Find<TextBlock>(window, "GrantTitle") is not null, () => Failure("The tool grant card never appeared.", window, log));
            Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM agent WHERE name = 'Grace'"));
            Assert.Equal("read", Find<TextBlock>(window, "GrantTools")!.Text);
            Screenshots.Save(window, "24-growth-tool-grant-card");

            Click(window, "ApproveGrantButton");
            await WaitForAsync(() => TextOf(window, "AddNotice").Contains("Grace is hired", StringComparison.Ordinal), () => Failure("The repeated hire never finished after the grant.", window, log));
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM agent WHERE name = 'Grace'"));
            Assert.Equal(2L, await ScalarAsync("SELECT count(*) FROM audit_log WHERE kind = 'company.agent_added'"));
            Screenshots.Save(window, "25-growth-grace-hired-after-grant");
            window.Close();

            // Both agents onboard on their own and become Active (doc 06).
            var active = false;
            for (var i = 0; i < 120 && !active; i++)
            {
                active = await ScalarAsync("SELECT count(*) FROM agent WHERE name IN ('Ada', 'Grace') AND state = 'active'") is 2L;
                if (!active)
                {
                    await Task.Delay(1000, _ct);
                }
            }

            Assert.True(active, "The hired agents never became Active.\nHost:\n" + server.HostOutput);
        }
        finally
        {
            if (head is not null)
            {
                await head.DisposeAsync();
            }

            Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", previousUrl);
            ClientServer.Use(previousEndpoint);
            ClientCredential.Clear();
            try
            {
                Directory.Delete(state, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class SoftwareBiometric : IBiometricPrompt
    {
        public ValueTask<BiometricOutcome> AuthenticateAsync(BiometricRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(BiometricOutcome.Succeeded);
    }

    private sealed class SoftwareSigner(string deviceId, ECDsa key) : IDeviceApprovalSigner
    {
        public string DeviceId { get; } = deviceId;

        public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken) =>
            ValueTask.FromResult(key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    private async Task<object?> ScalarAsync(string sql, params object[] args)
    {
        await using var command = new NpgsqlCommand(sql, await server.DataSource.OpenConnectionAsync(_ct));
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        try
        {
            return await command.ExecuteScalarAsync(_ct);
        }
        finally
        {
            await command.Connection!.DisposeAsync();
        }
    }

    private Task<object?> ExecAsync(string sql, params object[] args) => ScalarAsync(sql, args);

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static string TextOf(Control root, string name) => Find<TextBlock>(root, name)?.Text ?? "";

    private static void Type(Control root, string name, string text)
    {
        Find<TextBox>(root, name)!.Text = text;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Control root, string name)
    {
        Dispatcher.UIThread.RunJobs();
        Find<Button>(root, name)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private string Failure(string what, Control root, List<string> log) =>
        what + "\nTexts: " + string.Join(" | ", root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0)) + "\nLog: " + string.Join("\n", log) + "\nHost:\n" + server.HostOutput;

    private static async Task WaitForAsync(Func<bool> condition, Func<string> failure, TimeSpan? patience = null)
    {
        var deadline = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(60));
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail(failure());
    }
}
