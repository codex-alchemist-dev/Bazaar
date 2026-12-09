namespace Bazaar.Server.CredentialBroker.Tests;

public sealed class CredentialRotationTests
{
    private sealed class Rig
    {
        public CapturingAuditLog Audit { get; } = new();
        public FakeSecretClass Class { get; } = new("app-key");
        public FakeRotationStateStore State { get; } = new();
        public Microsoft.Extensions.Time.Testing.FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        public CredentialRotationService Service { get; }

        public Rig(CredentialBrokerOptions? options = null) =>
            Service = new CredentialRotationService([Class], State, options ?? new CredentialBrokerOptions(), new BrokerAuditor(Audit, Time), Time);
    }

    [Fact]
    public async Task A_successful_rotation_tests_the_new_key_then_retires_the_old_one()
    {
        var rig = new Rig();

        var result = await rig.Service.RotateAsync("app-key", RotationTrigger.OnDemand);

        Assert.Equal(RotationOutcome.Rotated, result.Outcome);
        Assert.Equal(["rewrap", "test", "retire"], rig.Class.Steps);
        Assert.Equal("new", rig.Class.ActiveKey);
        Assert.Equal(["credential.rotation.started", "credential.rotation.retired"], rig.Audit.Kinds);
        Assert.Equal(rig.Time.GetUtcNow(), rig.State.Last["app-key"]);
    }

    [Fact]
    public async Task A_failed_test_call_keeps_the_old_key_and_audits_the_failure()
    {
        var rig = new Rig();
        rig.Class.TestCallPasses = false;

        var result = await rig.Service.RotateAsync("app-key", RotationTrigger.OnDemand);

        Assert.Equal(RotationOutcome.TestCallFailed, result.Outcome);
        Assert.Equal("old", rig.Class.ActiveKey);
        Assert.DoesNotContain("retire", rig.Class.Steps);
        Assert.Contains("discard", rig.Class.Steps);
        Assert.Contains("credential.rotation.failed", rig.Audit.Kinds);
        Assert.DoesNotContain("credential.rotation.retired", rig.Audit.Kinds);
        Assert.False(rig.State.Last.ContainsKey("app-key"));
    }

    [Fact]
    public async Task A_class_that_waits_for_an_upload_reports_it_keeps_the_old_key_and_records_no_rotation()
    {
        var rig = new Rig();
        rig.Class.RewrapThrows = new RotationWaitingForUploadException("the owner has to upload a new private key");

        var result = await rig.Service.RotateAsync("app-key", RotationTrigger.OnDemand);

        Assert.Equal(RotationOutcome.WaitingForUpload, result.Outcome);
        Assert.Contains("waiting for upload", result.Detail, StringComparison.Ordinal);
        Assert.Contains("old key stays active", result.Detail, StringComparison.Ordinal);
        Assert.Equal("old", rig.Class.ActiveKey);
        Assert.Equal(["rewrap"], rig.Class.Steps);
        Assert.Equal(["credential.rotation.started", "credential.rotation.failed"], rig.Audit.Kinds);
        Assert.False(rig.State.Last.ContainsKey("app-key"));
    }

    [Fact]
    public async Task An_unknown_class_is_reported_and_a_failed_audit_rotates_nothing()
    {
        var rig = new Rig();

        Assert.Equal(RotationOutcome.UnknownClass, (await rig.Service.RotateAsync("nope", RotationTrigger.OnDemand)).Outcome);

        rig.Audit.Fail = true;
        Assert.Equal(RotationOutcome.Failed, (await rig.Service.RotateAsync("app-key", RotationTrigger.OnDemand)).Outcome);
        Assert.Empty(rig.Class.Steps);
    }

    [Fact]
    public async Task The_schedule_rotates_only_classes_whose_interval_has_passed()
    {
        var rig = new Rig(new CredentialBrokerOptions { RotationIntervalHours = System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.Add("app-key", 24) });
        rig.State.Last["app-key"] = rig.Time.GetUtcNow() - TimeSpan.FromHours(23);

        Assert.Empty(await rig.Service.RunDueAsync());

        rig.Time.Advance(TimeSpan.FromHours(2));
        var due = Assert.Single(await rig.Service.RunDueAsync());
        Assert.Equal(RotationOutcome.Rotated, due.Outcome);
        Assert.Contains("\"trigger\":\"Scheduled\"", rig.Audit.Entries[0].Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_never_rotated_class_is_due_at_once()
    {
        var rig = new Rig();

        Assert.Equal(RotationOutcome.Rotated, Assert.Single(await rig.Service.RunDueAsync()).Outcome);
    }

    [Fact]
    public void The_default_interval_applies_and_a_longer_setting_is_clamped()
    {
        var options = new CredentialBrokerOptions { RotationIntervalHours = System.Collections.Immutable.ImmutableDictionary<string, int>.Empty.Add("kek", 999999) };

        Assert.Equal(TimeSpan.FromHours(CredentialBrokerOptions.ShippedRotationIntervalHours), options.IntervalFor("provider-key"));
        Assert.Equal(TimeSpan.FromHours(CredentialBrokerOptions.ShippedRotationIntervalCeilingHours), options.IntervalFor("kek"));
        Assert.Single(options.Clamps);
    }
}
