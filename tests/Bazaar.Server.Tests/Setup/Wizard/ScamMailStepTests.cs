using Bazaar.Server.Setup;
using Cdax.Setup;

namespace Bazaar.Server.Tests.Setup.Wizard;

/// <summary>
/// The optional scam-mail protocol step (doc 45 section 1.11, step 12; doc 22 "Scam-baiting protocol"). It is shown only when email
/// is on, it is off by default, and declining it changes nothing (scam mail is quarantined either way).
/// </summary>
public sealed class ScamMailStepTests
{
    private const string _kekRef = "dpapi:C:\\ProgramData\\Bazaar\\kek.bin";
    private const string _anchor = "https://anchor.example.invalid/bazaar-audit";
    private const string _backup = "file:/mnt/backup/bazaar";

    private static readonly string[] _beforeEmail =
        ["Example Studio", "", "Owner", "", "dpapi", _kekRef, "", "", _anchor, _backup, "", "", "", "", "", "", "", ""];

    private static string[] Answers(params string[] emailAndScamMail) =>
        [.. _beforeEmail, .. emailAndScamMail, "", "", "", "", "", ""];

    private static async Task<(SetupWizardResult Result, ScriptedWizardPrompter Prompter)> RunAsync(params string[] emailAndScamMail)
    {
        var prompter = new ScriptedWizardPrompter(Answers(emailAndScamMail));
        var result = await new SetupWizardEngine(prompter, new RecordingBackend()).RunAsync(TestContext.Current.CancellationToken);
        return (result, prompter);
    }

    [Fact]
    public async Task Email_off_by_default_hides_the_scam_mail_step_and_writes_nothing()
    {
        var (result, prompter) = await RunAsync("");

        Assert.Contains(SetupWizardSteps.EmailEnabledQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(SetupWizardSteps.ScamMailConsiderQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(SetupWizardSteps.ScamMailAcknowledgeQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(result.SetArguments, flag => flag.StartsWith("scamMailProtocol", StringComparison.Ordinal));
        Assert.DoesNotContain(result.SetArguments, flag => flag.StartsWith("email.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Email_on_shows_the_step_and_it_defaults_to_off()
    {
        var (result, prompter) = await RunAsync("yes", "imap_smtp", "");

        Assert.Contains("email.enabled=true", result.SetArguments);
        Assert.Contains(SetupWizardSteps.ScamMailConsiderQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(SetupWizardSteps.ScamMailAcknowledgeQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(result.SetArguments, flag => flag.StartsWith("scamMailProtocol", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Declining_the_acknowledgement_leaves_the_protocol_off()
    {
        var (result, prompter) = await RunAsync("yes", "cloudflare", "yes", "no");

        Assert.Contains(SetupWizardSteps.ScamMailAcknowledgeQuestionId, prompter.AskedIds);
        Assert.DoesNotContain(result.SetArguments, flag => flag.StartsWith("scamMailProtocol", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_acknowledgement_feeds_the_scam_mail_plan_path()
    {
        var (result, _) = await RunAsync("yes", "cloudflare", "yes", "yes");

        Assert.Contains("scamMailProtocol.enabled=true", result.SetArguments);
    }

    [Fact]
    public void The_risk_text_names_every_risk_in_plain_words()
    {
        var text = SetupWizardSteps.ScamMailRiskText;
        string[] risks = ["real victims", "harassment complaints", "provoke criminals", "malware", "suspended", "jurisdiction", "counsel"];

        Assert.All(risks, risk => Assert.Contains(risk, text, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("always quarantined", text, StringComparison.Ordinal);
        var acknowledge = SetupWizardSteps.Create().SelectMany(step => step.Questions)
            .Single(question => question.Id == SetupWizardSteps.ScamMailAcknowledgeQuestionId);
        Assert.Equal(text, acknowledge.Intro);
        Assert.Equal("no", acknowledge.Default);
    }

    [Fact]
    public void The_dependent_questions_are_hidden_until_email_is_on()
    {
        var questions = SetupWizardSteps.Create().SelectMany(step => step.Questions).ToDictionary(question => question.Id);
        var off = new Dictionary<string, string>(StringComparer.Ordinal) { [SetupWizardSteps.EmailEnabledQuestionId] = "no" };
        var on = new Dictionary<string, string>(StringComparer.Ordinal) { [SetupWizardSteps.EmailEnabledQuestionId] = "yes" };

        Assert.False(SetupWizardSteps.IsShown(questions[SetupWizardSteps.ScamMailConsiderQuestionId], off));
        Assert.True(SetupWizardSteps.IsShown(questions[SetupWizardSteps.ScamMailConsiderQuestionId], on));
        Assert.False(SetupWizardSteps.IsShown(questions[SetupWizardSteps.ScamMailAcknowledgeQuestionId], on));
        Assert.False(SetupWizardSteps.IsShown(questions["email.backend"], off));
    }

    private sealed class RecordingBackend : ISetupWizardBackend
    {
        public SetupWizardReview DryRun(IReadOnlyList<string> setArguments) => new((int)SetupExitCode.InvalidInput, null, ["not checked here"]);

        public Task<SetupWizardReview> ApplyAsync(IReadOnlyList<string> setArguments, string planHash, SetupEntryPath entryPath, CancellationToken cancellationToken) =>
            Task.FromResult(new SetupWizardReview((int)SetupExitCode.Ok, planHash, ["applied"]));
    }
}
