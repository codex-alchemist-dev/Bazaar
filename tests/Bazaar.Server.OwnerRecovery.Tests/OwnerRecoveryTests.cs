using System.Security.Cryptography;
using Bazaar.Server.Alerts;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;

namespace Bazaar.Server.OwnerRecovery.Tests;

public sealed class OwnerRecoveryTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly KdfOptions _kdf = KdfOptions.Default;

    private sealed class Delivery : IShareDeliverySink
    {
        public Dictionary<string, byte[]> Sent { get; } = [];

        public Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default)
        {
            Sent[backupOwnerId] = envelope.ToArray();
            return Task.CompletedTask;
        }
    }

    private sealed class Publisher : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public List<string> Resolved { get; } = [];

        public bool Refuse { get; set; }

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            if (Refuse)
            {
                return ValueTask.FromResult<AlertPublishResult?>(null);
            }

            Published.Add(publication);
            return ValueTask.FromResult<AlertPublishResult?>(new AlertPublishResult(null!, true, false));
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add(fingerprint);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Enrolment : IDeviceEnrolment
    {
        public int CodesIssued { get; private set; }

        public Task<EnrolmentChallenge> BeginAsync(Guid humanId, Guid deviceId, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> IssueConsoleCodeAsync(Guid humanId, DateTimeOffset now, CancellationToken ct = default)
        {
            CodesIssued++;
            return Task.FromResult("CODE-123");
        }

        public Task<EnrolmentOutcome> CompleteAsync(EnrolmentRequest request, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Revoker(bool fail = false) : IOwnerDeviceRevoker
    {
        public List<string> Reasons { get; } = [];

        public Task<int> RevokeAllAsync(Guid ownerHumanId, string reason, CancellationToken ct = default)
        {
            if (fail)
            {
                throw new InvalidOperationException("boom");
            }

            Reasons.Add(reason);
            return Task.FromResult(2);
        }
    }

    private sealed class AlwaysValid : IHardwareKeyAssertionVerifier
    {
        public bool Verify(string caseId, string memberId, ReadOnlyMemory<byte> assertion) => true;
    }

    private static readonly Dictionary<string, string> _owners = new() { ["b1"] = "pw-one", ["b2"] = "pw-two", ["b3"] = "pw-three" };

    private static OwnerRecoveryCoordinator Coordinator(Delivery d, Publisher p, Enrolment e, IOwnerDeviceRevoker? r) =>
        new(d, new AlertsRecoveryAlertSink(p), e, r, p);

    [Fact]
    public async Task Shares_are_delivered_one_per_owner_and_any_k_recover_the_secret()
    {
        var d = new Delivery();
        var secret = RandomNumberGenerator.GetBytes(32);
        var check = await Coordinator(d, new Publisher(), new Enrolment(), null)
            .DistributeSharesAsync(secret, QuorumPolicy.Default, _owners, _kdf, TestContext.Current.CancellationToken);

        Assert.Equal(3, d.Sent.Count);
        var opened = _owners.Select(o => ShareEnvelope.Open(d.Sent[o.Key], o.Key, o.Value)).ToArray();
        var recovered = ShamirSecretSharing.Combine(opened.Take(2).Select(o => o.Share).ToArray(), opened[0].Threshold, check);
        Assert.Equal(secret, recovered);
        Assert.Throws<ShamirException>(() => ShamirSecretSharing.Combine(opened.Take(1).Select(o => o.Share).ToArray(), 2, check));
    }

    [Fact]
    public async Task Distribution_refuses_a_wrong_owner_count()
    {
        var c = Coordinator(new Delivery(), new Publisher(), new Enrolment(), null);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            c.DistributeSharesAsync(new byte[32], QuorumPolicy.Default, new Dictionary<string, string> { ["b1"] = "x" }, _kdf, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_envelope_opens_only_with_its_owner_and_passphrase_and_resists_tampering()
    {
        var d = new Delivery();
        await Coordinator(d, new Publisher(), new Enrolment(), null).DistributeSharesAsync(new byte[32], QuorumPolicy.Default, _owners, _kdf, TestContext.Current.CancellationToken);
        var env = d.Sent["b1"];

        Assert.ThrowsAny<CryptographicException>(() => ShareEnvelope.Open(env, "b1", "wrong"));
        Assert.ThrowsAny<CryptographicException>(() => ShareEnvelope.Open(env, "b2", "pw-one"));
        var tampered = (byte[])env.Clone();
        tampered[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => ShareEnvelope.Open(tampered, "b1", "pw-one"));
    }

    [Fact]
    public async Task Initiation_publishes_one_red_alert_and_resolves_it_on_cancel()
    {
        var p = new Publisher();
        var c = Coordinator(new Delivery(), p, new Enrolment(), null);
        var init = RecoveryCase.Initiate("case-1", QuorumPolicy.Default, "b1", ["dev-a"], ["b1", "b2", "b3"], _t0);
        await c.ApplyAsync(init, TestContext.Current.CancellationToken);

        var alert = Assert.Single(p.Published);
        Assert.Equal("red", alert.TierKey);
        Assert.Equal("backup.owner-recovery:case-1", alert.Fingerprint);
        Assert.Equal("dev-a", alert.PayloadIds["ownerDevices"]);
        Assert.Equal("owner", alert.OwningRole);
        Assert.Empty(p.Resolved);

        var cancelled = init.Case.StartTimeLock(_t0).Case.Cancel("dev-a", _t0.AddHours(1));
        await c.ApplyAsync(cancelled, TestContext.Current.CancellationToken);
        Assert.Equal(["backup.owner-recovery:case-1"], p.Resolved);
    }

    [Fact]
    public async Task A_refused_publish_stops_recovery_from_starting_silently()
    {
        var p = new Publisher { Refuse = true };
        var init = RecoveryCase.Initiate("case-1", QuorumPolicy.Default, "b1", ["dev-a"], ["b1"], _t0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Coordinator(new Delivery(), p, new Enrolment(), null).ApplyAsync(init, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RefusingRecoveryAlertSink().SendAsync(init.Alerts, TestContext.Current.CancellationToken));
    }

    private static RecoveryCase Completed()
    {
        var c = RecoveryCase.Initiate("case-1", QuorumPolicy.Default, "b1", ["dev-a"], ["b1", "b2", "b3"], _t0).Case.StartTimeLock(_t0).Case;
        foreach (var m in new[] { "b1", "b2" })
        {
            c = c.AcceptAssertion(m, new byte[] { 1 }, new AlwaysValid(), _t0.AddHours(1)).Case;
        }

        return c.Complete(_t0 + QuorumPolicy.Default.RecoveryTimeLock).Case;
    }

    [Fact]
    public async Task Enrolment_after_completion_revokes_old_keys_then_issues_a_code()
    {
        var e = new Enrolment();
        var r = new Revoker();
        var result = await Coordinator(new Delivery(), new Publisher(), e, r).EnrolNewOwnerDeviceAsync(Completed(), Guid.NewGuid(), _t0, TestContext.Current.CancellationToken);

        Assert.Equal(RecoveryEnrolmentStatus.Issued, result.Status);
        Assert.Equal("CODE-123", result.Code);
        Assert.Equal(2, result.RevokedDevices);
        Assert.Equal(["owner-recovery:case-1"], r.Reasons);
    }

    [Fact]
    public async Task Enrolment_fails_closed()
    {
        var waiting = RecoveryCase.Initiate("case-1", QuorumPolicy.Default, "b1", [], [], _t0).Case.StartTimeLock(_t0).Case;
        var e = new Enrolment();

        Assert.Equal(RecoveryEnrolmentStatus.CaseNotCompleted,
            (await Coordinator(new Delivery(), new Publisher(), e, new Revoker()).EnrolNewOwnerDeviceAsync(waiting, Guid.NewGuid(), _t0, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(RecoveryEnrolmentStatus.RevokerMissing,
            (await Coordinator(new Delivery(), new Publisher(), e, null).EnrolNewOwnerDeviceAsync(Completed(), Guid.NewGuid(), _t0, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(RecoveryEnrolmentStatus.RevokeFailed,
            (await Coordinator(new Delivery(), new Publisher(), e, new Revoker(fail: true)).EnrolNewOwnerDeviceAsync(Completed(), Guid.NewGuid(), _t0, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(0, e.CodesIssued);
    }

    [Fact]
    public void Quorum_sealed_bundle_needs_the_passphrase_and_the_secret()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var payload = new RecoveryBundlePayload(
            RecoveryBundlePayload.CurrentVersion, new Dictionary<string, string> { ["k"] = "v" }, new byte[32], null, [], [], []);
        var sealedBytes = RecoveryBundleSealer.SealWithQuorumSecret(payload, "pw", secret, _kdf);

        using var ok = RecoveryBundleSealer.UnsealWithQuorumSecret(sealedBytes, "pw", secret);
        Assert.Equal("v", ok.BootstrapReferences["k"]);
        Assert.Throws<RecoveryBundleException>(() => RecoveryBundleSealer.UnsealWithQuorumSecret(sealedBytes, "pw", RandomNumberGenerator.GetBytes(32)));
        Assert.Throws<RecoveryBundleException>(() => RecoveryBundleSealer.Unseal(sealedBytes, "pw"));
        Assert.False(new QuorumSettings().SealBundleWithQuorumKey);
    }
}
