using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Approvals.Avalonia;
using Bazaar.Client.Approvals.Broker;
using Bazaar.Client.Approvals.Phone;
using Bazaar.Contracts.Approvals;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Approvals.Tests;

public class BrokerCardsTests
{
    private const string _grantJson =
        "{\"agentId\":\"charles\",\"credentialKind\":\"githubapp\",\"installationId\":42,\"permissions\":{\"contents\":\"write\",\"metadata\":\"read\"},\"repositories\":[\"bazaar\",\"docs\"],\"service\":\"github\"}";

    private const string _pem = "-----BEGIN RSA PRIVATE KEY-----\nSECRETBODY\n-----END RSA PRIVATE KEY-----";

    private sealed class FakeApply(GrantApplyResult result = GrantApplyResult.Granted) : IGrantApplySender
    {
        public GrantApplyResult Result { get; set; } = result;

        public bool Throws { get; set; }

        public List<(Guid Id, GrantScopeDetails Grant)> Calls { get; } = [];

        public ValueTask<GrantApplyResult> ApplyAsync(Guid approvalId, GrantScopeDetails grant, CancellationToken cancellationToken)
        {
            Calls.Add((approvalId, grant));
            return Throws ? throw new HttpRequestException("down") : ValueTask.FromResult(Result);
        }
    }

    private sealed class FakeKeys : IGitHubAppKeyUploadClient
    {
        public List<string> Pending { get; } = ["charles"];

        public KeyUploadResult Result { get; set; } = KeyUploadResult.Stored;

        public HttpStatusCode? ListFails { get; set; }

        public List<(string Agent, string Pem)> Uploads { get; } = [];

        public string? PemSeenInViewModel { get; set; }

        public GitHubAppKeyUploadViewModel? Watch { get; set; }

        public ValueTask<IReadOnlyList<string>> ListPendingAsync(CancellationToken cancellationToken) =>
            ListFails is { } code ? throw new HttpRequestException("x", null, code) : ValueTask.FromResult<IReadOnlyList<string>>([.. Pending]);

        public ValueTask<KeyUploadResult> UploadAsync(string agentId, string privateKeyPem, CancellationToken cancellationToken)
        {
            PemSeenInViewModel = Watch?.Pem;
            Uploads.Add((agentId, privateKeyPem));
            return ValueTask.FromResult(Result);
        }
    }

    private static ApprovalCardDto GrantCard(string payload = _grantJson, string agent = "charles") =>
        Rig.Card() with { AgentId = agent, Tool = GrantScopeDetails.ToolName, PayloadText = payload, QuotedExcerpts = [] };

    [Fact]
    public void Grant_json_parses_into_every_field()
    {
        var d = GrantScopeDetails.TryParse(_grantJson)!;
        Assert.Equal(("charles", "github", "githubapp", 42L), (d.AgentId, d.Service, d.CredentialKind, d.InstallationId));
        Assert.Equal(["bazaar", "docs"], d.Repositories);
        Assert.Equal([new("contents", "write"), new("metadata", "read")], d.Permissions);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"agentId\":\"a\"}")]
    [InlineData("{\"agentId\":\"a\",\"service\":\"s\",\"credentialKind\":\"k\",\"installationId\":\"1\",\"repositories\":[],\"permissions\":{}}")]
    [InlineData("{\"agentId\":\"a\",\"service\":\"s\",\"credentialKind\":\"k\",\"installationId\":1,\"repositories\":[1],\"permissions\":{}}")]
    [InlineData("{\"agentId\":\"a\",\"service\":\"s\",\"credentialKind\":\"k\",\"installationId\":1,\"repositories\":[],\"permissions\":{\"x\":1}}")]
    public void Anything_else_does_not_parse(string payload) => Assert.Null(GrantScopeDetails.TryParse(payload));

    [Fact]
    public async Task Approving_a_grant_signs_through_the_gate_then_calls_apply()
    {
        using var rig = new Rig();
        var apply = new FakeApply();
        var card = GrantCard();
        var vm = new GrantScopeCardViewModel(rig.Gate, apply, card);

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);

        Assert.Equal(1, rig.Biometric.Calls);
        var sent = Assert.Single(rig.Sender.Sent);
        Assert.Equal(card.ApprovalId, sent.ApprovalId);
        Assert.Equal(card.ApprovalId, Assert.Single(apply.Calls).Id);
        Assert.Equal("Approved. The grant was written.", vm.Notice);
        Assert.False(vm.CanApprove);
    }

    [Fact]
    public async Task A_cancelled_biometric_sends_nothing_and_applies_nothing()
    {
        using var rig = new Rig();
        rig.Biometric.Outcome = BiometricOutcome.Cancelled;
        var apply = new FakeApply();
        var vm = new GrantScopeCardViewModel(rig.Gate, apply, GrantCard());

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);

        Assert.Empty(rig.Sender.Sent);
        Assert.Empty(apply.Calls);
        Assert.True(vm.CanApprove);
    }

    [Fact]
    public async Task Deny_never_calls_apply()
    {
        using var rig = new Rig();
        var apply = new FakeApply();
        var vm = new GrantScopeCardViewModel(rig.Gate, apply, GrantCard());

        await vm.DecideAsync(ApprovalDecisionKind.Deny);

        Assert.Single(rig.Sender.Sent);
        Assert.Empty(apply.Calls);
        Assert.Equal("Denied. No grant was written.", vm.Notice);
    }

    [Fact]
    public async Task An_unreadable_payload_cannot_be_approved()
    {
        using var rig = new Rig();
        var vm = new GrantScopeCardViewModel(rig.Gate, new FakeApply(), GrantCard("{\"pr\":12}"));

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);

        Assert.False(vm.CanApprove);
        Assert.Equal(0, rig.Biometric.Calls);
        Assert.Empty(rig.Sender.Sent);
    }

    [Fact]
    public async Task A_payload_for_another_agent_than_the_card_cannot_be_approved()
    {
        using var rig = new Rig();
        var vm = new GrantScopeCardViewModel(rig.Gate, new FakeApply(), GrantCard(agent: "someone-else"));

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);

        Assert.Empty(rig.Sender.Sent);
    }

    [Fact]
    public async Task A_transport_failure_after_approval_allows_apply_again_and_never_a_second_signature()
    {
        using var rig = new Rig();
        var apply = new FakeApply { Throws = true };
        var vm = new GrantScopeCardViewModel(rig.Gate, apply, GrantCard());

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);
        Assert.True(vm.CanApply);
        Assert.Contains("Try Apply again", vm.Notice);

        apply.Throws = false;
        await vm.ApplyAsync();

        Assert.Equal(2, apply.Calls.Count);
        Assert.Single(rig.Sender.Sent);
        Assert.False(vm.CanApply);
    }

    [Theory]
    [InlineData(GrantApplyResult.Refused, "refused")]
    [InlineData(GrantApplyResult.Expired, "expired")]
    [InlineData(GrantApplyResult.AlreadyUsed, "already used")]
    public async Task Apply_refusals_are_shown_and_not_retried(GrantApplyResult result, string fragment)
    {
        using var rig = new Rig();
        var vm = new GrantScopeCardViewModel(rig.Gate, new FakeApply(result), GrantCard());

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);

        Assert.Contains(fragment, vm.Notice);
        Assert.False(vm.CanApply);
    }

    [Theory]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nabc\n-----END RSA PRIVATE KEY-----", true)]
    [InlineData("  -----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----\n", true)]
    [InlineData("-----BEGIN PUBLIC KEY-----\nabc\n-----END PUBLIC KEY-----", false)]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nabc", false)]
    [InlineData("hello", false)]
    [InlineData("", false)]
    public void Sanity_check_looks_only_at_header_and_footer(string text, bool expected) =>
        Assert.Equal(expected, GitHubAppKeyUploadViewModel.LooksLikePrivateKeyPem(text));

    [Fact]
    public async Task Submit_clears_the_pem_before_sending_and_never_echoes_it()
    {
        var keys = new FakeKeys();
        var vm = new GitHubAppKeyUploadViewModel(keys);
        keys.Watch = vm;
        await vm.RefreshAsync();
        vm.Pem = _pem;

        await vm.SubmitAsync();

        Assert.Equal("", vm.Pem);
        Assert.Equal("", keys.PemSeenInViewModel);
        Assert.Equal(("charles", _pem), Assert.Single(keys.Uploads));
        Assert.DoesNotContain("SECRETBODY", vm.Notice);
        Assert.Contains("stored", vm.Notice);
    }

    [Theory]
    [InlineData(KeyUploadResult.InvalidKey)]
    [InlineData(KeyUploadResult.KeyUnchanged)]
    [InlineData(KeyUploadResult.Unavailable)]
    [InlineData(KeyUploadResult.Failed)]
    [InlineData(KeyUploadResult.TooLarge)]
    public async Task Errors_clear_the_pem_and_show_a_fixed_message_without_the_value(KeyUploadResult result)
    {
        var keys = new FakeKeys { Result = result };
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        vm.Pem = _pem;

        await vm.SubmitAsync();

        Assert.Equal("", vm.Pem);
        Assert.NotEmpty(vm.Notice);
        Assert.DoesNotContain("SECRETBODY", vm.Notice);
        Assert.DoesNotContain("BEGIN", vm.Notice);
    }

    [Fact]
    public async Task A_forbidden_upload_says_owner_only()
    {
        var keys = new FakeKeys { Result = KeyUploadResult.Forbidden };
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        vm.Pem = _pem;

        await vm.SubmitAsync();

        Assert.Equal("", vm.Pem);
        Assert.Contains("Only the owner", vm.Notice);
    }

    [Fact]
    public async Task A_forbidden_list_says_owner_only_and_offers_nothing()
    {
        var vm = new GitHubAppKeyUploadViewModel(new FakeKeys { ListFails = HttpStatusCode.Forbidden });

        await vm.RefreshAsync();

        Assert.Contains("Only the owner", vm.Notice);
        Assert.False(vm.HasPending);
    }

    [Fact]
    public async Task A_non_pem_text_is_refused_locally_and_cleared()
    {
        var keys = new FakeKeys();
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        vm.Pem = "my-password-hunter2";

        await vm.SubmitAsync();

        Assert.Empty(keys.Uploads);
        Assert.Equal("", vm.Pem);
        Assert.DoesNotContain("hunter2", vm.Notice);
    }

    [Fact]
    public async Task Nothing_is_sent_without_a_selected_agent()
    {
        var keys = new FakeKeys { Pending = { } };
        keys.Pending.Clear();
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        vm.Pem = _pem;

        await vm.SubmitAsync();

        Assert.Empty(keys.Uploads);
    }

    private static Window Show(Control content, object dataContext)
    {
        var window = new Window { Width = 420, Height = 1000, DataContext = dataContext, Content = content };
        window.Show();
        Flush(window);
        return window;
    }

    private static void Flush(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    [AvaloniaFact]
    public async Task Grant_card_renders_every_field_and_approves()
    {
        using var rig = new Rig();
        var apply = new FakeApply();
        var vm = new GrantScopeCardViewModel(rig.Gate, apply, GrantCard());
        var window = Show(new GrantScopeCardView(), vm);

        Assert.Equal("Agent: charles", Find<TextBlock>(window, "GrantAgentText").Text);
        Assert.Equal("Service: github", Find<TextBlock>(window, "GrantServiceText").Text);
        Assert.Equal("Credential kind: githubapp", Find<TextBlock>(window, "GrantKindText").Text);
        Assert.Equal("Installation: 42", Find<TextBlock>(window, "GrantInstallationText").Text);
        Assert.Equal("bazaar\ndocs", Find<TextBlock>(window, "GrantRepositoriesText").Text);
        Assert.Equal("contents: write\nmetadata: read", Find<TextBlock>(window, "GrantPermissionsText").Text);
        Assert.True(Find<Button>(window, "GrantApproveButton").IsEffectivelyEnabled);

        await vm.DecideAsync(ApprovalDecisionKind.ApproveOnce);
        Flush(window);

        Assert.Equal("Approved. The grant was written.", Find<TextBlock>(window, "GrantNoticeText").Text);
        Assert.False(Find<Button>(window, "GrantApproveButton").IsEffectivelyEnabled);
        Assert.False(Find<Button>(window, "GrantDenyButton").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public void Grant_card_with_an_unreadable_payload_has_a_disabled_approve()
    {
        using var rig = new Rig();
        var window = Show(new GrantScopeCardView(), new GrantScopeCardViewModel(rig.Gate, new FakeApply(), GrantCard("{}")));

        Assert.False(Find<Button>(window, "GrantApproveButton").IsEffectivelyEnabled);
        Assert.Contains("could not be read", Find<TextBlock>(window, "GrantNoticeText").Text);
    }

    [AvaloniaFact]
    public async Task Key_card_paste_box_is_emptied_after_send_and_the_notice_hides_the_key()
    {
        var keys = new FakeKeys { Result = KeyUploadResult.InvalidKey };
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        var window = Show(new GitHubAppKeyUploadView(), vm);

        var box = Find<TextBox>(window, "KeyPemBox");
        box.Text = _pem;
        Flush(window);
        Assert.Equal(_pem, vm.Pem);

        await vm.SubmitAsync();
        Flush(window);

        Assert.True(string.IsNullOrEmpty(box.Text));
        var notice = Find<TextBlock>(window, "KeyNoticeText").Text;
        Assert.DoesNotContain("SECRETBODY", notice);
        Assert.Equal(("charles", _pem), Assert.Single(keys.Uploads));
    }

    [AvaloniaFact]
    public async Task Key_card_with_nothing_pending_hides_the_paste_box()
    {
        var keys = new FakeKeys();
        keys.Pending.Clear();
        var vm = new GitHubAppKeyUploadViewModel(keys);
        await vm.RefreshAsync();
        var window = Show(new GitHubAppKeyUploadView(), vm);

        Assert.False(Find<TextBox>(window, "KeyPemBox").IsEffectivelyVisible);
        Assert.Equal("No GitHub App key upload is waiting.", Find<TextBlock>(window, "KeyNoticeText").Text);
    }

    private sealed class Source(params ApprovalCardDto[] cards) : IPendingApprovalSource
    {
        public ValueTask<IReadOnlyList<ApprovalCardDto>> ListPendingAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<ApprovalCardDto>>(cards);
    }

    [AvaloniaFact]
    public async Task The_pane_routes_grant_cards_and_shows_the_key_card_when_seams_exist()
    {
        using var rig = new Rig();
        var descriptor = new PaneDescriptor(PaneKinds.Approvals, ApprovalsPaneViewModel.DefaultTitle, string.Empty, System.Text.Json.JsonElement.Parse("{}"));
        var vm = new ApprovalsPaneViewModel(descriptor, rig.Gate, new Source(GrantCard(), Rig.Card()), grantApply: new FakeApply(), keyUploads: new FakeKeys());

        await vm.RefreshAsync();
        var window = Show(new ApprovalsPaneView(vm), null!);

        Assert.Single(vm.GrantScopes);
        Assert.Single(vm.Items);
        Assert.NotNull(window.GetVisualDescendants().OfType<GrantScopeCardView>().FirstOrDefault());
        Assert.NotNull(window.GetVisualDescendants().OfType<GitHubAppKeyUploadView>().FirstOrDefault());
    }

    [Fact]
    public async Task Without_the_apply_seam_a_grant_card_stays_in_the_generic_list()
    {
        using var rig = new Rig();
        var descriptor = new PaneDescriptor(PaneKinds.Approvals, ApprovalsPaneViewModel.DefaultTitle, string.Empty, System.Text.Json.JsonElement.Parse("{}"));
        var vm = new ApprovalsPaneViewModel(descriptor, rig.Gate, new Source(GrantCard()));

        await vm.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(vm.GrantScopes);
        Assert.Single(vm.Items);
        Assert.Null(vm.KeyUpload);
    }
}
