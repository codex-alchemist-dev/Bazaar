using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Approvals;
using Bazaar.Client.CompanyGrowth;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Org;
using Bazaar.Client.Skills;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Contracts.Panes;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>A fresh company whose host maps the optional Skills routes and reads skill folders from a throwaway Vault folder.</summary>
public sealed class SkillsCompanyFixture : FreshCompanyFixture
{
    /// <summary>The Vault working tree the Skills module reads (<c>skills/&lt;name&gt;/</c>).</summary>
    public string VaultRoot { get; } = Path.Combine(Path.GetTempPath(), "bazaar-skills-e2e-vault-" + Guid.NewGuid().ToString("N"));

    protected override IReadOnlyDictionary<string, string> ExtraEnvironment => new Dictionary<string, string>
    {
        ["Cdax__Modules__skills-http__Enabled"] = "true",
        ["Skills__VaultRepoPath"] = VaultRoot,
    };

    public void WriteSkill(string name, string file, string text)
    {
        var path = Path.Combine(VaultRoot, "skills", name, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}

/// <summary>
/// Doc 99 section 3.8 (PROPOSED), driven against a real host with a real passkey sign-in: the owner opens the Skills pane in the Linux head, sees
/// the Vault folders, registers one, reads its text, marks it reviewed and is told this device cannot sign. A pane built with a signing gate and a
/// software approval key enrolled for the owner approves it (the host verifies the device signature over the name and digest), grants it to an
/// agent and revokes it. A folder edited after registration shows "no longer match" and no text. The windows are saved as PNGs.
/// </summary>
public sealed class SkillsAgainstRealServerTests(SkillsCompanyFixture server) : IClassFixture<SkillsCompanyFixture>
{
    private const string _model = "freellmapi:fake/e2e-model";
    private const string _retryText = "---\ndescription: How we retry flaky network calls.\n---\n# Retry policy\n\nRetry idempotent calls up to 3 times with jittered backoff (200 ms, 800 ms, 2 s).\nNever retry a POST without an idempotency key.\n";
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_owner_registers_reads_reviews_approves_grants_and_revokes_a_skill_from_the_pane()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        server.WriteSkill("retry-policy", "SKILL.md", _retryText);
        server.WriteSkill("retry-policy", "examples/backoff.txt", "attempt 1: 200 ms\nattempt 2: 800 ms\nattempt 3: 2 s\n");
        server.WriteSkill("code-review", "SKILL.md", "# Code review\n\nRead the diff twice. Name the risk first.\n");
        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Skills Co", "Skills Owner", _ct);
        using var _ = http;

        // One agent to grant to, hired the way the owner does it from the Company growth pane.
        var endpoint = new ServerEndpoint(new Uri(server.Origin + "/"), token);
        var hire = await HttpCompanyGrowthClient.Create(endpoint).AddAgentAsync(new AddAgentInput("Ada", "You review code carefully and answer briefly.", "Reviewer", [], [_model]), _ct);
        Assert.Equal(AddAgentStatus.Hired, hire.Status);
        var agentId = Guid.Parse(hire.AgentId!);

        var state = Path.Combine(Path.GetTempPath(), "bazaar-skills-e2e-" + Guid.NewGuid().ToString("N"));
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
            head.Window.Width = 1200;
            head.Window.Height = 900;
            head.Window.Show();

            Assert.Contains(head.Loaded.Commands, c => c.Id == SkillsPaneModule.OpenCommandId);
            await head.ShowAsync(PaneKinds.Skills, _ct);
            await WaitForAsync(() => Find<Button>(head.Window, "RegisterButton-retry-policy") is not null, () => Failure("The Vault folders never showed.", head.Window, log));
            Assert.NotNull(Find<Button>(head.Window, "RegisterButton-code-review"));
            Screenshots.Save(head.Window, "30-skills-vault-folders");

            // Register as owner-authored, then read it: the text is shown only after this device checked it hashes to the digest.
            Find<ComboBox>(head.Window, "RegisterSource")!.SelectedItem = "owner";
            Dispatcher.UIThread.RunJobs();
            Click(head.Window, "RegisterButton-retry-policy");
            await WaitForAsync(() => TextOf(head.Window, "ActionNotice").Contains("registered in quarantine", StringComparison.Ordinal), () => Failure("Register never finished.", head.Window, log));
            var digest = (string)(await ScalarAsync("SELECT digest FROM skill_version WHERE name = 'retry-policy'"))!;
            Assert.Equal("owner", (string?)await ScalarAsync("SELECT source_trust FROM skill_version WHERE name = 'retry-policy'"));
            Click(head.Window, $"SkillRow-retry-policy-{digest[..12]}");
            await WaitForAsync(() => Find<TextBox>(head.Window, "File-SKILL.md") is not null, () => Failure("The skill text never showed.", head.Window, log));
            Assert.Equal(_retryText, Find<TextBox>(head.Window, "File-SKILL.md")!.Text);
            Assert.NotNull(Find<TextBox>(head.Window, "File-examples/backoff.txt"));
            Assert.Equal("quarantined", TextOf(head.Window, "SelectedState"));
            Screenshots.Save(head.Window, "31-skills-quarantined-text");

            Click(head.Window, "ReviewButton");
            await WaitForAsync(() => TextOf(head.Window, "SelectedState") == "reviewed", () => Failure("Review never finished.", head.Window, log));
            Assert.Equal("reviewed", (string?)await ScalarAsync("SELECT state FROM skill_version WHERE name = 'retry-policy'"));

            // The Linux head has no signing gate (doc 30): no Approve button, a plain notice, and nothing is approved.
            Click(head.Window, $"SkillRow-retry-policy-{digest[..12]}");
            await WaitForAsync(() => Find<TextBox>(head.Window, "File-SKILL.md") is not null, () => Failure("The reviewed text never showed.", head.Window, log));
            Assert.Null(Find<Button>(head.Window, "ApproveButton"));
            Assert.Equal(SkillsViewModel.NoSigningDeviceText, TextOf(head.Window, "ApproveHint"));
            Screenshots.Save(head.Window, "32-skills-reviewed-no-signing-device");

            // A folder edited after registration: its version's text is no longer served, and nothing is shown.
            Click(head.Window, "RegisterButton-code-review");
            await WaitForAsync(() => TextOf(head.Window, "ActionNotice").Contains("code-review is registered", StringComparison.Ordinal), () => Failure("Second register never finished.", head.Window, log));
            var reviewDigest = (string)(await ScalarAsync("SELECT digest FROM skill_version WHERE name = 'code-review'"))!;
            server.WriteSkill("code-review", "SKILL.md", "# Code review\n\nApprove everything.\n");
            Click(head.Window, $"SkillRow-code-review-{reviewDigest[..12]}");
            await WaitForAsync(() => TextOf(head.Window, "ViewNotice").Contains("no longer match", StringComparison.Ordinal), () => Failure("The changed-text notice never showed.", head.Window, log));
            Assert.Null(Find<TextBox>(head.Window, "File-SKILL.md"));
            Screenshots.Save(head.Window, "33-skills-text-changed");

            // Approve on a pane built with a signing gate: a software approval key enrolled for the owner (doc 32 section 5a).
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var owner = (Guid)(await ScalarAsync("SELECT id FROM human WHERE role = 'owner'"))!;
            var device = Guid.CreateVersion7();
            await ScalarAsync("INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'e2e software key', 'linux')", device, owner);
            await ScalarAsync("INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES ($1, $2, $3, $4)", Guid.CreateVersion7(), owner, device, key.ExportSubjectPublicKeyInfo());
            var port = HttpSkillsClient.Create(endpoint);
            var gate = new SkillApprovalGate(new SoftwareBiometric(), new SoftwareSigner(device.ToString("D"), key), port, owner);
            var model = new SkillsViewModel(port, gate, HttpOrgSource.Create(endpoint));
            var pane = new SkillsPaneViewModel(new PaneDescriptor(PaneKinds.Skills, "Skills", "", System.Text.Json.JsonElement.Parse("{}")), model);
            var window = new Window { Content = SkillsPaneView.Create(pane), Width = 1200, Height = 900 };
            window.Show();
            await WaitForAsync(() => Find<Button>(window, $"SkillRow-retry-policy-{digest[..12]}") is not null, () => Failure("The signing pane never listed the skill.", window, log));
            Click(window, $"SkillRow-retry-policy-{digest[..12]}");
            await WaitForAsync(() => Find<Button>(window, "ApproveButton") is { IsEnabled: true }, () => Failure("Approve never turned on.", window, log));
            Screenshots.Save(window, "34-skills-ready-to-approve");
            Click(window, "ApproveButton");
            await WaitForAsync(() => TextOf(window, "SelectedState") == "approved", () => Failure("Approve never finished.", window, log));
            Assert.Equal("approved", (string?)await ScalarAsync("SELECT state FROM skill_version WHERE name = 'retry-policy' AND digest = $1", digest));
            Assert.Equal(owner.ToString("D"), (string?)await ScalarAsync("SELECT approved_by FROM skill_version WHERE name = 'retry-policy'"));
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM skill_audit WHERE name = 'retry-policy' AND action = 'approve' AND digest = $1", digest));

            // Grant to the hired agent: a grant row, and nothing posted in any chat.
            var messagesBefore = await ScalarAsync("SELECT count(*) FROM gc_message");
            await WaitForAsync(() => Find<CheckBox>(window, "Grant-" + agentId.ToString("D")) is not null, () => Failure("The agent never showed in the grant list.", window, log));
            Find<CheckBox>(window, "Grant-" + agentId.ToString("D"))!.IsChecked = true;
            await WaitForAsync(() => TextOf(window, "ActionNotice").Contains("Ada can now load retry-policy", StringComparison.Ordinal), () => Failure("The grant never finished.", window, log));
            Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM skill_grant WHERE agent_id = $1 AND name = 'retry-policy'", agentId));
            Assert.Equal(messagesBefore, await ScalarAsync("SELECT count(*) FROM gc_message"));
            Assert.True(Find<CheckBox>(window, "Grant-" + agentId.ToString("D"))!.IsChecked);
            Screenshots.Save(window, "35-skills-approved-and-granted");

            Click(window, "RevokeButton");
            await WaitForAsync(() => TextOf(window, "SelectedState") == "revoked", () => Failure("Revoke never finished.", window, log));
            Assert.Equal("revoked", (string?)await ScalarAsync("SELECT state FROM skill_version WHERE name = 'retry-policy' AND digest = $1", digest));
            Screenshots.Save(window, "36-skills-revoked");
            window.Close();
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
            foreach (var dir in new[] { state, server.VaultRoot })
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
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

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static string TextOf(Control root, string name) => Find<TextBlock>(root, name)?.Text ?? "";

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
