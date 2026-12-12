using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Client.Approvals;
using Bazaar.Client.Org;

namespace Bazaar.Client.Skills.Tests;

public sealed class SkillsViewModelTests
{
    internal static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal const string AgentId = "22222222-2222-2222-2222-222222222222";

    internal sealed class Biometric(BiometricOutcome outcome = BiometricOutcome.Succeeded) : IBiometricPrompt
    {
        public int Calls { get; private set; }

        public ValueTask<BiometricOutcome> AuthenticateAsync(BiometricRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(outcome);
        }
    }

    internal sealed class Signer(ECDsa key) : IDeviceApprovalSigner
    {
        public string DeviceId => "device-1";

        public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken) =>
            ValueTask.FromResult(key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    internal sealed class Org : IOrgSnapshotSource
    {
        public Task<OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new OrgSnapshot([], [new OrgAgentSummary(AgentId, "Ada")], []));
    }

    [Fact]
    public async Task The_list_groups_versions_by_state_and_offers_unregistered_folders()
    {
        var port = new FakeSkillsPort();
        var d = port.AddFolder("alpha", "# Alpha\nDo it.");
        port.AddFolder("beta", "# Beta");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Approved, "owner", "Alpha", 10, "owner"));
        var model = new SkillsViewModel(port);

        await model.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Single(model.InState(SkillVersionState.Approved));
        Assert.Empty(model.InState(SkillVersionState.Quarantined));
        Assert.Equal(["beta"], model.UnregisteredFolders);
        Assert.Equal("", model.ListNotice);
    }

    [Fact]
    public async Task A_404_without_a_skills_error_says_the_routes_are_off_and_403_says_owner_only()
    {
        var port = new FakeSkillsPort { ListStatus = SkillsCallStatus.NotServed };
        var model = new SkillsViewModel(port);
        await model.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SkillsViewModel.NotServedText, model.ListNotice);

        port.ListStatus = SkillsCallStatus.NotOwner;
        await model.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SkillsViewModel.NotOwnerText, model.ListNotice);
    }

    [Fact]
    public async Task Register_review_approve_grant_and_revoke_run_through_the_port_and_the_signature_verifies()
    {
        var port = new FakeSkillsPort();
        port.AddFolder("alpha", "# Alpha\nDo it carefully.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var biometric = new Biometric();
        var gate = new SkillApprovalGate(biometric, new Signer(key), port, Owner);
        var model = new SkillsViewModel(port, gate, new Org());
        await model.LoadAsync(TestContext.Current.CancellationToken);

        model.RegisterSource = "owner";
        await model.RegisterAsync("alpha", TestContext.Current.CancellationToken);
        Assert.Contains("register alpha owner", port.Calls);
        var version = Assert.Single(model.InState(SkillVersionState.Quarantined));

        await model.SelectAsync(version, TestContext.Current.CancellationToken);
        Assert.NotNull(model.SelectedFiles);
        Assert.Equal("# Alpha\nDo it carefully.", model.SelectedFiles!.Files[0].Text);
        Assert.True(model.CanReview);
        Assert.False(model.CanApprove);

        await model.ReviewAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SkillVersionState.Reviewed, model.Selected!.State);
        await model.SelectAsync(model.Selected, TestContext.Current.CancellationToken);
        Assert.True(model.CanApprove);

        await model.ApproveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, biometric.Calls);
        Assert.Equal(SkillVersionState.Approved, model.Selected!.State);
        var (payload, signature) = port.Approval!.Value;
        Assert.Equal("skills.approve", payload.Action);
        Assert.Equal(Owner, payload.HumanId);
        Assert.Equal(SkillApprovalGate.ArgsHashFor("alpha", version.Digest), payload.ArgsHash);
        Assert.Equal(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("skill:alpha\n" + version.Digest)), payload.ArgsHash);
        Assert.True(key.VerifyData(OwnerSignedPayload.Build(payload), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.True(payload.ExpiresAt - payload.IssuedAt <= TimeSpan.FromMinutes(5));

        Assert.True(model.CanGrant);
        Assert.False(model.IsGranted(AgentId));
        await model.SetGrantAsync(AgentId, true, TestContext.Current.CancellationToken);
        Assert.True(model.IsGranted(AgentId));
        Assert.Contains("Ada can now load alpha", model.ActionNotice, StringComparison.Ordinal);

        await model.RevokeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SkillVersionState.Revoked, model.Selected!.State);
        Assert.False(model.CanGrant);
    }

    [Fact]
    public async Task Text_that_does_not_hash_to_the_digest_is_not_shown_and_approve_stays_off()
    {
        var port = new FakeSkillsPort();
        var d = port.AddFolder("alpha", "# Alpha");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Reviewed, "external", null, 7, null));
        port.TamperFiles = v => v with { Files = [v.Files[0] with { Text = "# Alpha, but different" }] };
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var model = new SkillsViewModel(port, new SkillApprovalGate(new Biometric(), new Signer(key), port, Owner));
        await model.LoadAsync(TestContext.Current.CancellationToken);

        await model.SelectAsync(model.Versions[0], TestContext.Current.CancellationToken);

        Assert.Null(model.SelectedFiles);
        Assert.False(model.CanApprove);
        Assert.Contains("do not hash", model.ViewNotice, StringComparison.Ordinal);
        await model.ApproveAsync(TestContext.Current.CancellationToken);
        Assert.Null(port.Approval);
    }

    [Fact]
    public async Task A_changed_vault_folder_shows_text_changed_and_no_text()
    {
        var port = new FakeSkillsPort();
        var d = port.AddFolder("alpha", "# Alpha");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Quarantined, "external", null, 7, null));
        port.AddFolder("alpha", "# Alpha edited");
        var model = new SkillsViewModel(port);
        await model.LoadAsync(TestContext.Current.CancellationToken);

        await model.SelectAsync(model.Versions[0], TestContext.Current.CancellationToken);

        Assert.Null(model.SelectedFiles);
        Assert.Contains("no longer match", model.ViewNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_signing_gate_approve_is_never_sent()
    {
        var port = new FakeSkillsPort();
        var d = port.AddFolder("alpha", "# Alpha");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Reviewed, "external", null, 7, null));
        var model = new SkillsViewModel(port);
        await model.LoadAsync(TestContext.Current.CancellationToken);
        await model.SelectAsync(model.Versions[0], TestContext.Current.CancellationToken);

        Assert.False(model.CanSign);
        Assert.False(model.CanApprove);
        await model.ApproveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SkillsViewModel.NoSigningDeviceText, model.ActionNotice);
        Assert.DoesNotContain(port.Calls, c => c.StartsWith("approve", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agent_authored_refusal_is_shown_in_words()
    {
        var port = new FakeSkillsPort { ActionStatus = SkillsCallStatus.AgentAuthoredNotAllowed };
        var d = port.AddFolder("alpha", "# Alpha");
        port.Versions.Add(new SkillVersionInfo("alpha", d, SkillVersionState.Quarantined, "agent", null, 7, null));
        var model = new SkillsViewModel(port);
        await model.LoadAsync(TestContext.Current.CancellationToken);
        await model.SelectAsync(model.Versions[0], TestContext.Current.CancellationToken);

        await model.ReviewAsync(TestContext.Current.CancellationToken);

        Assert.Contains("skills.allow_agent_authored", model.ActionNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_name_is_refused_before_any_request()
    {
        var port = new FakeSkillsPort();
        var model = new SkillsViewModel(port);
        await model.RegisterAsync("Not A Name", TestContext.Current.CancellationToken);
        Assert.Empty(port.Calls);
        Assert.Contains("lower-case", model.ActionNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void The_digest_check_matches_the_server_rule_and_accepts_a_stripped_byte_order_mark()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'#', (byte)' ', (byte)'A'];
        var digest = Bazaar.Skills.SkillDigest.Compute([new Bazaar.Skills.SkillFile("SKILL.md", bom)]);
        var view = new SkillFilesView("a", digest, "owner", [new SkillFileView("SKILL.md", bom.Length, Convert.ToHexStringLower(SHA256.HashData(bom)), "# A")]);
        Assert.True(SkillsViewModel.Matches(view, digest));
        Assert.False(SkillsViewModel.Matches(view with { Files = [view.Files[0] with { Path = "../x" }] }, digest));
        Assert.False(SkillsViewModel.Matches(view, new string('0', 64)));
    }
}
