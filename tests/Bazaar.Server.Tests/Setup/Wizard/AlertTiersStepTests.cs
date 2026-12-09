using Bazaar.Server.Alerts;
using Bazaar.Server.Setup;
using Bazaar.Server.Setup.Host;
using Bazaar.Setup.Naming;
using Cdax.Setup;

namespace Bazaar.Server.Tests.Setup.Wizard;

/// <summary>The optional alert tiers step (docs/design/96 WP-A7): off by default, two to six tiers, checked by the real plan rules.</summary>
public sealed class AlertTiersStepTests
{
    private const string _kekRef = "dpapi:C:\\ProgramData\\Bazaar\\kek.bin";
    private const string _anchor = "https://anchor.example.invalid/bazaar-audit";
    private const string _backup = "file:/mnt/backup/bazaar";

    private static readonly IReadOnlyDictionary<string, string?> _noEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    // Answers up to and including the email question, then the alert tier answers, then the three remote answers and the hash.
    private static string[] Answers(params string[] alerts) =>
        ["Example Studio", "", "Owner", "", "dpapi", _kekRef, "", "", _anchor, _backup, "", "", "", "", "", "", "", "", "", .. alerts, "", "", "", "", ""];

    private static Task<SetupWizardResult> RunAsync(params string[] alerts) =>
        new SetupWizardEngine(new ScriptedWizardPrompter(Answers(alerts)), new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

    [Fact]
    public void The_step_sits_between_scam_mail_and_owner_recovery()
    {
        var ids = SetupWizardSteps.Create().Select(step => step.Id).ToList();

        Assert.Equal(ids.IndexOf("scamMail") + 1, ids.IndexOf(AlertTiersStep.StepId));
        Assert.Equal(ids.IndexOf(OwnerRecoveryQuorumStep.StepId) - 1, ids.IndexOf(AlertTiersStep.StepId));
    }

    [Fact]
    public async Task Answering_nothing_writes_no_alert_setting_and_leaves_the_tier_question_unasked()
    {
        var prompter = new ScriptedWizardPrompter(Answers(""));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.SetArguments, flag => flag.Contains("alerts", StringComparison.Ordinal));
        Assert.DoesNotContain(AlertTiersStep.TiersQuestionId, prompter.AskedIds);
        Assert.Contains(AlertTiersStep.ChangeQuestionId, prompter.AskedIds);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Yes_with_no_pick_writes_the_shipped_three()
    {
        var result = await RunAsync("yes", "");

        Assert.Contains("settings.alerts.tiers=[\"green\",\"yellow\",\"red\"]", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Yes_with_a_pick_writes_the_chosen_tiers_in_rank_order()
    {
        // Options: 1 blue, 2 green, 3 yellow, 4 orange, 5 red, 6 black. Typed out of order on purpose.
        var result = await RunAsync("yes", "5,2,4,3");

        Assert.Contains("settings.alerts.tiers=[\"green\",\"yellow\",\"orange\",\"red\"]", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task All_six_tiers_pass_the_plan_rules()
    {
        var result = await RunAsync("yes", "1,2,3,4,5,6");

        Assert.Contains("settings.alerts.tiers=[\"blue\",\"green\",\"yellow\",\"orange\",\"red\",\"black\"]", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Two_tiers_pass_the_plan_rules()
    {
        var result = await RunAsync("yes", "2,5");

        Assert.Contains("settings.alerts.tiers=[\"green\",\"red\"]", result.SetArguments);
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task A_single_pick_keeps_the_shipped_three()
    {
        var result = await RunAsync("yes", "5");

        Assert.Contains("settings.alerts.tiers=[\"green\",\"yellow\",\"red\"]", result.SetArguments);
    }

    [Theory]
    [InlineData("[\"green\"]")]
    [InlineData("[\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\"]")]
    [InlineData("[\"green\",\"green\"]")]
    public void The_plan_check_refuses_a_tier_list_outside_two_to_six_distinct_keys(string json)
    {
        var merged = SetupDoorOverlay.Merge(SetupFixtures.Valid, ["settings.alerts.tiers=" + json], _noEnvironment, RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
        var load = SetupPlanLoader.Load(merged.MergedJson!, RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);

        Assert.Contains(load.Issues, issue => issue.Path.Contains("alerts.tiers", StringComparison.Ordinal));
    }

    [Fact]
    public void The_catalogue_matches_the_names_the_alert_module_has_policy_keys_for()
    {
        Assert.Equal(AlertPolicySettings.TierCatalogue, AlertTiersStep.Catalogue);
        Assert.Equal(AlertSettings.Tiers.Default, AlertTiersStep.ShippedTiers);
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
