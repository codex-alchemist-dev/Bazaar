using System.Text;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Setup.Naming;
using Cdax.Setup;

namespace Bazaar.Server.Setup;

/// <summary>
/// The "Model sources" step of the setup wizard (doc 45 step 9, screen 6 of section 1.16.4). It shows the free-tier warnings of the
/// FreeLLMAPI guided setup (doc 05), asks for a recorded acknowledgement before any free-tier source is accepted, lists the sources of
/// <see cref="BazaarSetupNaming.ModelSources"/> (the neutral defaults plus FreeLLMAPI), refuses subscription logins with the reason, and writes the default routing preset.
/// </summary>
/// <remarks>
/// The acknowledgement is the registry setting <c>gateway.free_tier.training_acknowledged</c>, so it is stored by the plan's settings
/// step and audited like any other setting write. No key value is asked here: a source that takes a key gets the reference
/// <c>secret://bazaar/providers/&lt;id&gt;/key</c> in the plan, and the operator stores the key under it afterwards. Sources written
/// are the catalogue's only: a custom proxy or local runtime outside it is added in the admin panel (doc 05, add-provider form).
/// </remarks>
public static class ModelSourcesStep
{
    /// <summary>The step id the progress bar and tests use.</summary>
    public const string StepId = "models";

    /// <summary>The question id of the acknowledgement.</summary>
    public const string AcknowledgementQuestionId = "models.freeTierAcknowledged";

    /// <summary>The question id of the source list.</summary>
    public const string SourcesQuestionId = "models.sources";

    /// <summary>The question id of the optional check for a source that is not in the list.</summary>
    public const string OtherSourceQuestionId = "models.otherSource";

    /// <summary>The question id of the default preset.</summary>
    public const string PresetQuestionId = "models.defaultPreset";

    /// <summary>The plan path of the acknowledgement: the registry key <c>gateway.free_tier.training_acknowledged</c>.</summary>
    public const string AcknowledgementPlanPath = "settings.gateway.free_tier.training_acknowledged";

    /// <summary>The shipped default preset (doc 45 step 9): the free lane, which spends nothing.</summary>
    public const string DefaultPreset = "free-lane";

    /// <summary>The refusal shown for a subscription login, on any route.</summary>
    public const string SubscriptionRefusal =
        "Subscription logins (Claude Pro or Max, ChatGPT, Gemini CLI, Copilot) are refused on every route: the provider's terms do not allow a third party to carry them. Use an API key.";

    private const string _anthropicDirect = "anthropic-direct";
    private const string _localKind = "local";
    private const int _maxPresetLength = 63;
    private const string _presetMessage = "The preset must be a lower-case slug: letters, digits and dashes, up to 63 characters.";
    private const string _otherMessage = "Only the sources in the list can be set here. A custom proxy or local runtime is added in the admin panel after setup.";
    private const string _sourcesPrompt = "Numbers of the sources to add, separated by commas, or press Enter for none";
    private const string _sourcesIntro = SubscriptionRefusal + " No key is typed here: a source that takes a key gets a secret:// reference and you store the key under it afterwards.";

    private static readonly string[] _subscriptionMarkers =
    [
        "subscription", "claude pro", "claude max", "pro/max", "pro or max", "chatgpt", "copilot", "gemini cli", "gemini-cli",
        "claude code", "oauth", "sk-ant-oat", "sk-ant-ort",
    ];

    /// <summary>The step, ready to add to the wizard's step list.</summary>
    public static WizardStep Create() => new(StepId, "Model sources", Questions(BazaarSetupNaming.ModelSources));

    /// <summary>
    /// True when a source needs the free-tier acknowledgement before it is accepted: every source except the owner's own Anthropic
    /// key and a local runtime, since the others can carry or pool free tiers.
    /// </summary>
    public static bool RequiresAcknowledgement(ModelSourceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Id != _anthropicDirect && entry.Kind != _localKind;
    }

    /// <summary>The warning text the wizard shows: the FreeLLMAPI free-tier warnings of doc 05, step 2.</summary>
    public static string WarningText()
    {
        var text = new StringBuilder();
        foreach (var warning in FreeLlmApiWarnings.All.Where(w => w.Id is FreeLlmApiWarnings.FreeTierTrainingId or FreeLlmApiWarnings.ProviderTermsId or FreeLlmApiWarnings.NoSubscriptionCredentialsId))
        {
            text.Append(warning.Text).Append(' ');
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>True when the text names a subscription login.</summary>
    public static bool LooksLikeSubscriptionLogin(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return _subscriptionMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<WizardQuestion> Questions(IModelSourceCatalogue catalogue) =>
    [
        new WizardQuestion
        {
            Id = AcknowledgementQuestionId,
            Intro = "Model sources. " + WarningText(),
            Prompt = "Do you acknowledge that some free tiers train on prompts, and that provider terms are yours to check? Free-tier sources are not accepted without it.",
            Kind = WizardQuestionKind.Confirm,
            PlanPath = AcknowledgementPlanPath,
            Default = "no",
            PlanValueWhenYes = "true",
            NoMessage = "Not acknowledged. Only your own Anthropic key and local runtimes are offered next; free-tier sources need the acknowledgement.",
        },
        SourcesQuestion(catalogue, acknowledged: false) with
        {
            Refine = answers => SourcesQuestion(catalogue, answers.TryGetValue(AcknowledgementQuestionId, out var answer) && answer == "yes"),
        },
        new WizardQuestion
        {
            Id = OtherSourceQuestionId,
            Prompt = "Another source or login by name? Press Enter to skip. Subscription logins are refused",
            Kind = WizardQuestionKind.Text,
            Optional = true,
            Hint = _otherMessage,
            Validate = text => LooksLikeSubscriptionLogin(text) ? SubscriptionRefusal : _otherMessage,
        },
        new WizardQuestion
        {
            Id = PresetQuestionId,
            Prompt = "Default routing preset for new agents",
            Kind = WizardQuestionKind.Text,
            PlanPath = "models.defaultPreset",
            Default = DefaultPreset,
            Hint = _presetMessage,
            Validate = text => IsSlug(text) ? null : _presetMessage,
        },
    ];

    /// <summary>The sources question: without the acknowledgement, only sources that need none are offered.</summary>
    private static WizardQuestion SourcesQuestion(IModelSourceCatalogue catalogue, bool acknowledged) => new()
    {
        Id = SourcesQuestionId,
        Prompt = _sourcesPrompt,
        Kind = WizardQuestionKind.MultiChoice,
        PlanPath = "models.sources",
        Intro = _sourcesIntro,
        Options = catalogue.Entries.Where(e => acknowledged || !RequiresAcknowledgement(e)).Select(e => e.Id).ToList(),
        JoinChoices = chosen => JoinSources(catalogue, chosen, acknowledged),
    };

    /// <summary>
    /// The sources as a JSON array of <c>{id, keyRef}</c>. A source that needs the acknowledgement is dropped when it is missing, so
    /// no path writes a free-tier source without it. Ids come from the catalogue, so no escaping is needed.
    /// </summary>
    private static string JoinSources(IModelSourceCatalogue catalogue, IReadOnlyList<string> chosen, bool acknowledged)
    {
        var items = new List<string>();
        foreach (var id in chosen.Distinct(StringComparer.Ordinal))
        {
            if (!catalogue.TryGet(id, out var entry) || entry is null || (!acknowledged && RequiresAcknowledgement(entry)))
            {
                continue;
            }

            items.Add(entry.TakesKey
                ? $"{{\"id\":\"{entry.Id}\",\"keyRef\":\"secret://bazaar/providers/{entry.Id}/key\"}}"
                : $"{{\"id\":\"{entry.Id}\"}}");
        }

        return "[" + string.Join(",", items) + "]";
    }

    private static bool IsSlug(string text) =>
        text.Length is >= 1 and <= _maxPresetLength
        && char.IsAsciiLetterOrDigit(text[0])
        && text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}
