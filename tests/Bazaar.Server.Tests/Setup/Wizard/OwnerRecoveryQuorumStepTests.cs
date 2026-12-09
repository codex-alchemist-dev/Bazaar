using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.OwnerRecovery;
using Bazaar.Server.Setup;
using Bazaar.Server.Setup.Host;
using Bazaar.Setup.Naming;
using Cdax.Setup;

namespace Bazaar.Server.Tests.Setup.Wizard;

/// <summary>The optional owner recovery quorum step (doc 48 sections 7 and 7a, PROPOSED): off by default, floors as in the quorum policy.</summary>
public sealed class OwnerRecoveryQuorumStepTests
{
    private const string _kekRef = "dpapi:C:\\ProgramData\\Bazaar\\kek.bin";
    private const string _anchor = "https://anchor.example.invalid/bazaar-audit";
    private const string _backup = "file:/mnt/backup/bazaar";

    private static readonly IReadOnlyDictionary<string, string?> _noEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    // Answers up to and including the email question, then the alert tier question (no), then the quorum answers, then remote access and the hash.
    private static string[] Answers(params string[] quorum) =>
        ["Example Studio", "", "Owner", "", "dpapi", _kekRef, "", "", _anchor, _backup, "", "", "", "", "", "", "", "", "", "", .. quorum, "", "", "", ""];

    private static Task<SetupWizardResult> RunAsync(params string[] quorum) =>
        new SetupWizardEngine(new ScriptedWizardPrompter(Answers(quorum)), new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

    [Fact]
    public void The_step_sits_after_alert_tiers_and_before_remote_access()
    {
        var ids = SetupWizardSteps.Create().Select(step => step.Id).ToList();

        Assert.Equal(ids.IndexOf(AlertTiersStep.StepId) + 1, ids.IndexOf(OwnerRecoveryQuorumStep.StepId));
        Assert.Equal(ids.IndexOf(RemoteAccessStep.StepId) - 1, ids.IndexOf(OwnerRecoveryQuorumStep.StepId));
    }

    [Fact]
    public async Task Answering_nothing_writes_nothing_and_asks_only_the_first_question()
    {
        var prompter = new ScriptedWizardPrompter(Answers(""));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.SetArguments, flag => flag.Contains("owner_recovery", StringComparison.Ordinal));
        Assert.Contains(OwnerRecoveryQuorumStep.ChangeQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(OwnerRecoveryQuorumStep.CountQuestionId, prompter.AskedIds);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Yes_with_all_defaults_writes_the_shipped_two_of_three_with_a_72_hour_lock_and_no_sealing()
    {
        var result = await RunAsync("yes", "", "", "", "");

        Assert.Contains("settings.backup.owner_recovery.backup_owner_count=3", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.threshold=2", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.recovery_time_lock_hours=72", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.seal_bundle_with_quorum_key=false", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Three_of_five_is_written()
    {
        var result = await RunAsync("yes", "5", "3", "96", "no");

        Assert.Contains("settings.backup.owner_recovery.backup_owner_count=5", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.threshold=3", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.recovery_time_lock_hours=96", result.SetArguments);
        Assert.Contains("settings.backup.owner_recovery.seal_bundle_with_quorum_key=false", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Sealing_is_written_only_when_asked_for()
    {
        var result = await RunAsync("yes", "3", "2", "72", "yes");

        Assert.Contains("settings.backup.owner_recovery.seal_bundle_with_quorum_key=true", result.SetArguments);
    }

    [Fact]
    public async Task One_backup_owner_with_threshold_one_is_accepted()
    {
        var result = await RunAsync("yes", "1", "", "72", "no");

        Assert.Contains("settings.backup.owner_recovery.threshold=1", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Threshold_one_with_several_owners_is_refused_with_a_message_then_asked_again()
    {
        var prompter = new ScriptedWizardPrompter(Answers("yes", "3", "1", "2", "72", "no"));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

        Assert.Contains(prompter.Lines, message => message.Contains("1 is refused", StringComparison.Ordinal));
        Assert.Contains("settings.backup.owner_recovery.threshold=2", result.SetArguments);
        Assert.DoesNotContain("settings.backup.owner_recovery.threshold=1", result.SetArguments);
    }

    [Fact]
    public async Task A_threshold_above_the_count_is_refused()
    {
        var prompter = new ScriptedWizardPrompter(Answers("yes", "3", "4", "3", "72", "no"));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

        Assert.Contains(prompter.Lines, message => message.Contains("between 2 and 3", StringComparison.Ordinal));
        Assert.Contains("settings.backup.owner_recovery.threshold=3", result.SetArguments);
    }

    [Fact]
    public async Task A_time_lock_below_24_hours_is_refused()
    {
        var prompter = new ScriptedWizardPrompter(Answers("yes", "3", "2", "23", "24", "no"));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

        Assert.Contains(prompter.Lines, message => message.Contains("24 to 720", StringComparison.Ordinal));
        Assert.Contains("settings.backup.owner_recovery.recovery_time_lock_hours=24", result.SetArguments);
        Assert.DoesNotContain("settings.backup.owner_recovery.recovery_time_lock_hours=23", result.SetArguments);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10")]
    [InlineData("x")]
    [InlineData("-1")]
    public void A_count_outside_one_to_nine_is_refused(string text) =>
        Assert.NotNull(OwnerRecoveryQuorumStep.ValidateCount(text));

    [Theory]
    [InlineData("721")]
    [InlineData("0")]
    [InlineData("1.5")]
    public void A_lock_outside_24_to_720_hours_is_refused(string text) =>
        Assert.NotNull(OwnerRecoveryQuorumStep.ValidateLockHours(text));

    [Fact]
    public void The_seal_question_defaults_to_no_and_carries_the_warning()
    {
        var question = OwnerRecoveryQuorumStep.Create().Questions.Single(q => q.Id == OwnerRecoveryQuorumStep.SealQuestionId);

        Assert.Equal("no", question.Default);
        Assert.Contains("shares are distributed", question.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shipped_values_equal_the_quorum_policy_default()
    {
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultBackupOwners, QuorumPolicy.Default.BackupOwnerCount);
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultThreshold, QuorumPolicy.Default.Threshold);
        Assert.Equal(QuorumPolicy.Default.RecoveryTimeLock, TimeSpan.FromHours(OwnerRecoveryQuorumStep.DefaultTimeLockHours));
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultBackupOwners, OwnerRecoverySettings.BackupOwnerCount.Default);
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultThreshold, OwnerRecoverySettings.Threshold.Default);
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultTimeLockHours, OwnerRecoverySettings.RecoveryTimeLockHours.Default);
        Assert.False(OwnerRecoverySettings.SealBundleWithQuorumKey.Default);
        Assert.Equal(OwnerRecoveryQuorumStep.DefaultBackupOwners, new QuorumSettings().BackupOwnerCount);
        Assert.False(new QuorumSettings().SealBundleWithQuorumKey);
    }

    [Fact]
    public void The_step_floors_agree_with_the_quorum_policy_for_every_count_threshold_and_lock()
    {
        Assert.Equal(OwnerRecoveryQuorumStep.MinTimeLockHours, (int)QuorumPolicy.MinimumRecoveryTimeLock.TotalHours);
        Assert.Equal(OwnerRecoveryQuorumStep.MaxTimeLockHours, (int)QuorumPolicy.MaximumRecoveryTimeLock.TotalHours);

        for (var count = 0; count <= 11; count++)
        {
            for (var threshold = 0; threshold <= 12; threshold++)
            {
                var step = count is >= 1 and <= OwnerRecoveryQuorumStep.MaxBackupOwners
                    && OwnerRecoveryQuorumStep.ValidateThreshold(count, threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)) is null;
                var policy = Accepts(() => QuorumPolicy.Create(count, threshold, QuorumPolicy.Default.RecoveryTimeLock)) && count <= OwnerRecoveryQuorumStep.MaxBackupOwners;

                Assert.True(step == policy, $"n={count}, k={threshold}: step accepts {step}, policy accepts {policy}.");
            }
        }

        for (var hours = 0; hours <= 800; hours++)
        {
            var step = OwnerRecoveryQuorumStep.ValidateLockHours(hours.ToString(System.Globalization.CultureInfo.InvariantCulture)) is null;
            var policy = Accepts(() => QuorumPolicy.Create(3, 2, TimeSpan.FromHours(hours)));

            Assert.True(step == policy, $"lock={hours}h: step accepts {step}, policy accepts {policy}.");
        }
    }

    [Fact]
    public void The_plan_check_accepts_the_keys_and_refuses_a_lock_below_24_hours()
    {
        var good = Load("settings.backup.owner_recovery.recovery_time_lock_hours=48");
        var bad = Load("settings.backup.owner_recovery.recovery_time_lock_hours=12");

        Assert.DoesNotContain(good.Issues, issue => issue.Path.Contains("owner_recovery", StringComparison.Ordinal));
        Assert.Contains(bad.Issues, issue => issue.Path.Contains("owner_recovery", StringComparison.Ordinal));
    }

    private static bool Accepts(Func<QuorumPolicy> create)
    {
        try
        {
            create();
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static SetupLoadResult Load(string setArgument)
    {
        var merged = SetupDoorOverlay.Merge(SetupFixtures.Valid, [setArgument], _noEnvironment, RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
        return SetupPlanLoader.Load(merged.MergedJson!, RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
    }

    /// <summary>The real overlay and loader over the catalog, with the apply recorded instead of run.</summary>
    private sealed class CatalogBackend : ISetupWizardBackend
    {
        private static readonly RegistrySetupSettingCatalog _catalog = RegistrySetupSettingCatalog.Known;

        public SetupWizardReview DryRun(IReadOnlyList<string> setArguments)
        {
            var merged = SetupDoorOverlay.Merge(null, setArguments, _noEnvironment, _catalog, BazaarSetupNaming.Options);
            if (merged.MergedJson is null)
            {
                return new SetupWizardReview((int)SetupExitCode.InvalidInput, null, ["Error"]);
            }

            var load = SetupPlanLoader.Load(merged.MergedJson, _catalog, BazaarSetupNaming.Options);
            return new SetupWizardReview((int)load.ExitCode, load.Plan is null ? null : load.PlanHash, [$"Plan hash: {load.PlanHash}"]);
        }

        public Task<SetupWizardReview> ApplyAsync(IReadOnlyList<string> setArguments, string planHash, SetupEntryPath entryPath, CancellationToken cancellationToken) =>
            Task.FromResult(new SetupWizardReview((int)SetupExitCode.Ok, planHash, ["applied"]));
    }
}
