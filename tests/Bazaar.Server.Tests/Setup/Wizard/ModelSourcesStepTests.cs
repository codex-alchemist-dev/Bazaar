using Bazaar.Setup.Naming;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Setup;
using Bazaar.Server.Setup.Host;
using Cdax.Setup;

namespace Bazaar.Server.Tests.Setup.Wizard;

public sealed class ModelSourcesStepTests
{
    private const string _kekRef = "dpapi:C:\\ProgramData\\Bazaar\\kek.bin";
    private const string _anchor = "https://anchor.example.invalid/bazaar-audit";
    private const string _backup = "file:/mnt/backup/bazaar";
    private const string _freeTierWarning = "Some free tiers train on prompts";

    /// <summary>The answers up to the modules step, then the four model-source answers, then the email answer, the alert tiers answer, then the three remote-access answers and the hash.</summary>
    private static string[] Answers(params string[] models) =>
        ["Example Studio", "", "Owner", "", "dpapi", _kekRef, "", "", _anchor, _backup, "", "", "", "", .. models, "", "", "", "", "", "", ""];

    private static WizardQuestion Question(string id) =>
        ModelSourcesStep.Create().Questions.Single(question => question.Id == id);

    private static async Task<(SetupWizardResult Result, ScriptedWizardPrompter Prompter)> RunAsync(params string[] models)
    {
        var prompter = new ScriptedWizardPrompter(Answers(models));
        var result = await new SetupWizardEngine(prompter, new CatalogBackend()).RunAsync(TestContext.Current.CancellationToken);
        return (result, prompter);
    }

    [Fact]
    public void The_step_follows_the_modules_step_and_comes_before_remote_access()
    {
        var ids = SetupWizardSteps.Create().Select(step => step.Id).ToList();

        Assert.Equal(ids.IndexOf("modules") + 1, ids.IndexOf(ModelSourcesStep.StepId));
        Assert.True(ids.IndexOf(ModelSourcesStep.StepId) < ids.IndexOf(RemoteAccessStep.StepId));
    }

    [Fact]
    public async Task The_free_tier_warning_is_shown_before_the_sources_are_asked()
    {
        var (_, prompter) = await RunAsync("yes", "", "", "");

        var warning = prompter.Lines.FindIndex(line => line.Contains(_freeTierWarning, StringComparison.Ordinal));
        var asked = prompter.AskedIds.IndexOf(ModelSourcesStep.AcknowledgementQuestionId);
        Assert.True(warning >= 0, "the warning text was never shown");
        Assert.True(asked < prompter.AskedIds.IndexOf(ModelSourcesStep.SourcesQuestionId));
        Assert.Contains(_freeTierWarning, ModelSourcesStep.WarningText(), StringComparison.Ordinal);
        Assert.Contains(FreeLlmApiWarnings.All.Single(w => w.Id == FreeLlmApiWarnings.FreeTierTrainingId).Text, ModelSourcesStep.WarningText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_yes_is_recorded_as_the_acknowledgement_setting_and_a_free_tier_source_is_accepted()
    {
        // Options with the acknowledgement: anthropic-direct, gemini, openai, openrouter, huggingface, freellmapi, ollama, lm-studio.
        var (result, _) = await RunAsync("yes", "6", "", "");

        Assert.Contains("settings.gateway.free_tier.training_acknowledged=true", result.SetArguments);
        Assert.Contains(result.SetArguments, flag => flag.StartsWith("models.sources=", StringComparison.Ordinal) && flag.Contains("\"id\":\"freellmapi\"", StringComparison.Ordinal)
            && flag.Contains("secret://bazaar/providers/freellmapi/key", StringComparison.Ordinal));
        Assert.Equal((int)SetupExitCode.Ok, result.ExitCode);
    }

    [Fact]
    public async Task Without_the_acknowledgement_no_free_tier_source_is_offered_or_written()
    {
        // Options without it: anthropic-direct, ollama, lm-studio.
        var (result, _) = await RunAsync("no", "1,2", "", "");

        Assert.DoesNotContain(result.SetArguments, flag => flag.StartsWith("settings.gateway", StringComparison.Ordinal));
        var sources = Assert.Single(result.SetArguments, flag => flag.StartsWith("models.sources=", StringComparison.Ordinal));
        Assert.Contains("\"id\":\"anthropic-direct\"", sources, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"ollama\"", sources, StringComparison.Ordinal);
        Assert.DoesNotContain("freellmapi", sources, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sources_question_refines_to_the_free_tier_free_options_until_acknowledged()
    {
        var question = Question(ModelSourcesStep.SourcesQuestionId);

        var before = question.Refine!(new Dictionary<string, string>());
        var after = question.Refine!(new Dictionary<string, string> { [ModelSourcesStep.AcknowledgementQuestionId] = "yes" });

        Assert.Equal(["anthropic-direct", "ollama", "lm-studio"], before.Options);
        Assert.Contains("freellmapi", after.Options);
        Assert.Equal("[]", before.JoinChoices!(["freellmapi", "openrouter"]));
    }

    [Theory]
    [InlineData("Claude Pro login")]
    [InlineData("claude max subscription")]
    [InlineData("ChatGPT Plus")]
    [InlineData("gemini-cli")]
    [InlineData("GitHub Copilot")]
    [InlineData("sk-ant-oat01-CANARY")]
    public void A_subscription_login_is_refused_with_the_reason_and_the_text_is_not_echoed(string text)
    {
        var problem = Question(ModelSourcesStep.OtherSourceQuestionId).Validate!(text);

        Assert.Equal(ModelSourcesStep.SubscriptionRefusal, problem);
        Assert.DoesNotContain(text, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_catalogue_offers_no_subscription_credential_kind()
    {
        Assert.All(ModelSourceCatalogue.Default.Entries, entry => Assert.True(entry.AuthKind is "api_key" or "bearer" or "none"));
        Assert.Contains("refused on every route", Question(ModelSourcesStep.SourcesQuestionId).Intro, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_default_preset_is_the_free_lane_and_a_bad_preset_is_refused()
    {
        var (result, _) = await RunAsync("no", "", "", "");

        Assert.Contains("models.defaultPreset=free-lane", result.SetArguments);
        Assert.NotNull(Question(ModelSourcesStep.PresetQuestionId).Validate!("Free Lane"));
        Assert.Null(Question(ModelSourcesStep.PresetQuestionId).Validate!("free-lane"));
    }

    [Fact]
    public void No_question_asks_for_a_key_value()
    {
        Assert.DoesNotContain(ModelSourcesStep.Create().Questions, question => question.Kind == WizardQuestionKind.Secret);
    }

    /// <summary>The real overlay and loader over the real settings catalog, with the apply recorded instead of run.</summary>
    private sealed class CatalogBackend : ISetupWizardBackend
    {
        private static readonly RegistrySetupSettingCatalog _catalog = RegistrySetupSettingCatalog.Known;

        private static readonly IReadOnlyDictionary<string, string?> _noEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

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

public sealed class ModulesStepTests
{
    private static WizardQuestion Modules() =>
        SetupWizardSteps.Create().SelectMany(step => step.Questions).Single(question => question.Id == "modules");

    [Fact]
    public void Choosing_no_optional_module_leaves_the_plan_at_its_default_so_it_is_not_held()
    {
        Assert.Equal("[]", Modules().JoinChoices!([]));
        Assert.Equal("[]", Modules().JoinChoices!([SetupWizardSteps.AlwaysModule]));
    }

    [Fact]
    public void An_optional_module_is_listed_after_the_always_present_one()
    {
        Assert.Equal("[\"Bazaar.GC\",\"Bazaar.Calendar\"]", Modules().JoinChoices!(["Bazaar.Calendar"]));
    }
}
