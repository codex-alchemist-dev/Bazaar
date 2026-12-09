using System.Globalization;
using Cdax.Setup;

namespace Bazaar.Server.Setup;

/// <summary>
/// The optional "Owner recovery quorum" step of the setup wizard (doc 48 sections 7 and 7a, PROPOSED). The number of backup owners (n), the
/// threshold (k) and the time lock are OPEN in doc 48, so they are operator settings with the protective shipped default of 2 of 3 and a
/// 72 hour lock. The first question is off by default and writes nothing: an install that answers nothing keeps those values. Answering
/// yes asks n, k, the lock in hours and whether to also seal the recovery bundle with the quorum key, and writes the registry keys
/// <c>backup.owner_recovery.*</c> (the settings form of the configuration section <c>Bazaar:Backup:OwnerRecovery</c>).
/// </summary>
/// <remarks>
/// The step carries the key names as text and has no reference to the Owner Recovery module or the backup component, so a build without
/// the module lists the step but the plan check refuses the unknown keys, as for any setting. The floors repeat
/// <c>QuorumPolicy.Create</c> (k = 1 refused when n &gt; 1, k at most n, lock between 24 hours and 30 days); a test over both fails if they drift.
/// Shares are not distributed here: that is the module's job after apply.
/// </remarks>
public static class OwnerRecoveryQuorumStep
{
    /// <summary>The step id the progress bar and tests use.</summary>
    public const string StepId = "ownerRecovery";

    /// <summary>The id of the question that asks whether to change the quorum at all.</summary>
    public const string ChangeQuestionId = "ownerRecovery.customise";

    /// <summary>The id of the backup owner count question.</summary>
    public const string CountQuestionId = "ownerRecovery.backupOwners";

    /// <summary>The id of the threshold question.</summary>
    public const string ThresholdQuestionId = "ownerRecovery.threshold";

    /// <summary>The id of the time lock question.</summary>
    public const string TimeLockQuestionId = "ownerRecovery.timeLockHours";

    /// <summary>The id of the bundle sealing question.</summary>
    public const string SealQuestionId = "ownerRecovery.sealBundle";

    /// <summary>The plan path of the backup owner count (registry key <c>backup.owner_recovery.backup_owner_count</c>).</summary>
    public const string CountPlanPath = "settings.backup.owner_recovery.backup_owner_count";

    /// <summary>The plan path of the threshold.</summary>
    public const string ThresholdPlanPath = "settings.backup.owner_recovery.threshold";

    /// <summary>The plan path of the time lock in hours.</summary>
    public const string TimeLockPlanPath = "settings.backup.owner_recovery.recovery_time_lock_hours";

    /// <summary>The plan path of the bundle sealing flag.</summary>
    public const string SealPlanPath = "settings.backup.owner_recovery.seal_bundle_with_quorum_key";

    /// <summary>The most backup owners accepted.</summary>
    public const int MaxBackupOwners = 9;

    /// <summary>The shipped number of backup owners.</summary>
    public const int DefaultBackupOwners = 3;

    /// <summary>The shipped threshold.</summary>
    public const int DefaultThreshold = 2;

    /// <summary>The shortest time lock, in hours. A floor, not a setting.</summary>
    public const int MinTimeLockHours = 24;

    /// <summary>The longest time lock, in hours (30 days).</summary>
    public const int MaxTimeLockHours = 720;

    /// <summary>The shipped time lock, in hours.</summary>
    public const int DefaultTimeLockHours = 72;

    /// <summary>The warning shown with the sealing question (doc 48 section 7a).</summary>
    public const string SealWarning =
        "Sealing makes opening the recovery bundle need the passphrase and k shares. Turn it on only after the shares are distributed to the backup owners; "
        + "turned on before that, the bundle cannot be opened.";

    private const string _countMessage = "Give a whole number of backup owners from 1 to 9.";

    private const string _lockMessage = "Give the time lock as whole hours from 24 to 720.";

    /// <summary>The step, ready to add to the wizard's step list.</summary>
    public static WizardStep Create() => new(StepId, "Owner recovery quorum (optional)",
    [
        new WizardQuestion
        {
            Id = ChangeQuestionId,
            Prompt = "Change the owner recovery quorum? The shipped default is 2 of 3 backup owners with a 72 hour time lock. Answer no to keep it; you can change it later in the admin panel.",
            Kind = WizardQuestionKind.Confirm,
            Default = "no",
            NoMessage = "The owner recovery quorum stays at 2 of 3 with a 72 hour time lock.",
        },
        new WizardQuestion
        {
            Id = CountQuestionId,
            Prompt = "Number of backup owners (n), 1 to 9",
            Kind = WizardQuestionKind.Text,
            PlanPath = CountPlanPath,
            Default = Text(DefaultBackupOwners),
            Hint = _countMessage,
            Validate = ValidateCount,
        },
        new WizardQuestion
        {
            Id = ThresholdQuestionId,
            Prompt = "Shares needed to recover (k)",
            Kind = WizardQuestionKind.Text,
            PlanPath = ThresholdPlanPath,
            Default = Text(DefaultThreshold),
            Refine = ThresholdQuestion,
        },
        new WizardQuestion
        {
            Id = TimeLockQuestionId,
            Prompt = "Time lock in hours, 24 to 720. Owner devices can cancel a recovery during the lock",
            Kind = WizardQuestionKind.Text,
            PlanPath = TimeLockPlanPath,
            Default = Text(DefaultTimeLockHours),
            Hint = _lockMessage,
            Validate = ValidateLockHours,
        },
        new WizardQuestion
        {
            Id = SealQuestionId,
            Prompt = "Also seal the recovery bundle with the quorum key? " + SealWarning,
            Kind = WizardQuestionKind.Confirm,
            PlanPath = SealPlanPath,
            Default = "no",
            PlanValueWhenYes = "true",
            PlanValueWhenNo = "false",
        },
    ]);

    /// <summary>The check for the number of backup owners; null when acceptable.</summary>
    public static string? ValidateCount(string text) =>
        TryWhole(text, out var count) && count is >= 1 and <= MaxBackupOwners ? null : _countMessage;

    /// <summary>The check for the time lock in hours; null when acceptable.</summary>
    public static string? ValidateLockHours(string text) =>
        TryWhole(text, out var hours) && hours is >= MinTimeLockHours and <= MaxTimeLockHours ? null : _lockMessage;

    /// <summary>The check for the threshold given the owner count: 1 only for one owner, otherwise 2 to n. Null when acceptable.</summary>
    public static string? ValidateThreshold(int count, string text)
    {
        if (count == 1)
        {
            return TryWhole(text, out var only) && only == 1 ? null : "With one backup owner the threshold must be 1.";
        }

        return TryWhole(text, out var threshold) && threshold >= 2 && threshold <= count
            ? null
            : $"With {count} backup owners the threshold must be between 2 and {count}; 1 is refused because one person would then be enough.";
    }

    private static WizardQuestion ThresholdQuestion(IReadOnlyDictionary<string, string> answers)
    {
        var count = answers.TryGetValue(CountQuestionId, out var text) && TryWhole(text, out var parsed) ? parsed : DefaultBackupOwners;
        var defaultThreshold = count == 1 ? 1 : Math.Min(DefaultThreshold, count);
        return new WizardQuestion
        {
            Id = ThresholdQuestionId,
            Prompt = count == 1 ? "Shares needed to recover (k), which is 1 with one backup owner" : $"Shares needed to recover (k), 2 to {count}; 1 is refused",
            Kind = WizardQuestionKind.Text,
            PlanPath = ThresholdPlanPath,
            Default = Text(defaultThreshold),
            Validate = value => ValidateThreshold(count, value),
        };
    }

    private static bool TryWhole(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
