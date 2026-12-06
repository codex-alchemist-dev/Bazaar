using Cdax.Setup;

namespace Bazaar.Server.Setup;

/// <summary>
/// The optional "Alert tiers" step of the setup wizard (docs/design/96 WP-A7, section 4). Alerts ship with three tiers, green,
/// yellow and red, and that is what an install gets when the operator answers nothing: the first question is off by default and
/// writes nothing. Answering yes offers the tier names the Alert module has policy keys for, lowest to highest, and writes the
/// chosen list to <c>alerts.tiers</c> (two to six). The step carries the key name as text and has no reference to the Alert module, so
/// a build without the module lists the step but the plan check refuses the unknown key, as for any setting. Tier policy (reminder
/// intervals, channels) is set afterwards in the admin panel or with <c>settings.alerts.policy.*</c>.
/// </summary>
public static class AlertTiersStep
{
    /// <summary>The step id the progress bar and tests use.</summary>
    public const string StepId = "alerts";

    /// <summary>The id of the question that asks whether to change the tiers at all.</summary>
    public const string ChangeQuestionId = "alerts.customise";

    /// <summary>The id of the question that picks the tiers.</summary>
    public const string TiersQuestionId = "alerts.tiers";

    /// <summary>The plan path of the tier list: the registry key <c>alerts.tiers</c>.</summary>
    public const string TiersPlanPath = "settings.alerts.tiers";

    /// <summary>The fewest tiers the module accepts.</summary>
    public const int MinTiers = 2;

    /// <summary>The most tiers the module accepts.</summary>
    public const int MaxTiers = 6;

    /// <summary>The shipped tiers, written when the operator picks fewer than <see cref="MinTiers"/>.</summary>
    public static IReadOnlyList<string> ShippedTiers { get; } = ["green", "yellow", "red"];

    /// <summary>The tier names offered, lowest to highest. The chosen ones keep this order, so the last chosen is the top tier.</summary>
    public static IReadOnlyList<string> Catalogue { get; } = ["blue", "green", "yellow", "orange", "red", "black"];

    /// <summary>The step, ready to add to the wizard's step list.</summary>
    public static WizardStep Create() => new(StepId, "Alert tiers (optional)",
    [
        new WizardQuestion
        {
            Id = ChangeQuestionId,
            Prompt = "Change the alert tiers? Alerts ship with green, yellow and red. Answer no to keep them; you can change them later in the admin panel.",
            Kind = WizardQuestionKind.Confirm,
            Default = "no",
            NoMessage = "The alert tiers stay green, yellow and red.",
        },
        new WizardQuestion
        {
            Id = TiersQuestionId,
            Prompt = "Numbers of the tiers to use, separated by commas, two to six. The last number is the top tier, which is never quieted. Fewer than two keeps green, yellow and red",
            Intro = "Tiers from lowest to highest, in the order listed.",
            Kind = WizardQuestionKind.MultiChoice,
            PlanPath = TiersPlanPath,
            Options = Catalogue,
            JoinChoices = JoinTiers,
        },
    ]);

    /// <summary>The JSON list the plan takes: the chosen names in catalogue order, or the shipped tiers when fewer than two were chosen.</summary>
    internal static string JoinTiers(IReadOnlyList<string> chosen)
    {
        var picked = Catalogue.Where(name => chosen.Contains(name, StringComparer.Ordinal)).ToList();
        var tiers = picked.Count is >= MinTiers and <= MaxTiers ? picked : [.. ShippedTiers];
        return "[" + string.Join(",", tiers.Select(tier => "\"" + tier + "\"")) + "]";
    }
}
