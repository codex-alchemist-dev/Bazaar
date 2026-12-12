using System.Security.Cryptography;
using Bazaar.Client.Approvals;

namespace Bazaar.Client.Skills.Tests;

public sealed class SkillApprovalGateTests
{
    private static SkillVersionInfo Reviewed(FakeSkillsPort port)
    {
        var d = port.AddFolder("alpha", "# Alpha");
        var v = new SkillVersionInfo("alpha", d, SkillVersionState.Reviewed, "owner", null, 7, null);
        port.Versions.Add(v);
        return v;
    }

    [Fact]
    public async Task Only_the_card_button_counts_and_only_a_reviewed_version()
    {
        var port = new FakeSkillsPort();
        var version = Reviewed(port);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var gate = new SkillApprovalGate(new SkillsViewModelTests.Biometric(), new SkillsViewModelTests.Signer(key), port, SkillsViewModelTests.Owner);

        Assert.Equal(SkillApprovalRefusal.NotFromCard, (await gate.ApproveAsync(version, ApprovalInputSource.Dictation, TestContext.Current.CancellationToken)).Refusal);
        Assert.Equal(SkillApprovalRefusal.InvalidVersion, (await gate.ApproveAsync(version with { State = SkillVersionState.Quarantined }, ApprovalInputSource.CardButton, TestContext.Current.CancellationToken)).Refusal);
        Assert.Null(port.Approval);
    }

    [Fact]
    public async Task A_cancelled_biometric_sends_nothing_and_can_be_tried_again_but_a_sent_approval_is_never_signed_twice()
    {
        var port = new FakeSkillsPort();
        var version = Reviewed(port);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cancelled = new SkillApprovalGate(new SkillsViewModelTests.Biometric(BiometricOutcome.Cancelled), new SkillsViewModelTests.Signer(key), port, SkillsViewModelTests.Owner);
        Assert.Equal(SkillApprovalRefusal.BiometricCancelled, (await cancelled.ApproveAsync(version, ApprovalInputSource.CardButton, TestContext.Current.CancellationToken)).Refusal);
        Assert.Null(port.Approval);

        var gate = new SkillApprovalGate(new SkillsViewModelTests.Biometric(), new SkillsViewModelTests.Signer(key), port, SkillsViewModelTests.Owner);
        Assert.True((await gate.ApproveAsync(version, ApprovalInputSource.CardButton, TestContext.Current.CancellationToken)).IsApproved);
        Assert.Equal(SkillApprovalRefusal.AlreadyDecided, (await gate.ApproveAsync(version, ApprovalInputSource.CardButton, TestContext.Current.CancellationToken)).Refusal);
    }

    [Fact]
    public async Task A_server_refusal_is_reported_and_not_resent()
    {
        var port = new FakeSkillsPort { ActionStatus = SkillsCallStatus.SignatureRefused };
        var version = Reviewed(port);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var gate = new SkillApprovalGate(new SkillsViewModelTests.Biometric(), new SkillsViewModelTests.Signer(key), port, SkillsViewModelTests.Owner);

        var result = await gate.ApproveAsync(version, ApprovalInputSource.CardButton, TestContext.Current.CancellationToken);

        Assert.Equal(SkillApprovalRefusal.ServerRefused, result.Refusal);
        Assert.Equal(SkillsCallStatus.SignatureRefused, result.ServerStatus);
        Assert.Single(port.Calls, c => c.StartsWith("approve", StringComparison.Ordinal));
    }
}
