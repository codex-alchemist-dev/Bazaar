using Cdax.Settings;

namespace Bazaar.Server.ToolHooks;

/// <summary>The tool-hook settings (doc 80 section 6.4a, PROPOSED). Install scope; the registry audits every change.</summary>
public static class ToolHookSettings
{
    /// <summary>Shortest hook timeout in milliseconds.</summary>
    public const int HookTimeoutMinMs = 100;

    /// <summary>Longest hook timeout in milliseconds.</summary>
    public const int HookTimeoutMaxMs = 30000;

    /// <summary><c>toolhooks.mode</c>: <c>normal</c>, <c>plan</c> or <c>ask-all</c>. There is no mode that skips approval.</summary>
    public static readonly SettingKey<string> Mode = new(
        "toolhooks.mode", "normal", SettingScope.Install, SettingRole.Operator,
        "Tool-hook mode: normal, plan (read-only tools only) or ask-all (every non-read call asks unless an allow rule lists it).",
        ApprovalTier.Tier2, validate: CheckMode);

    /// <summary><c>toolhooks.rules</c>: the company-tier rule list, as JSON. Empty by default.</summary>
    public static readonly SettingKey<string> Rules = new(
        "toolhooks.rules", "[]", SettingScope.Install, SettingRole.Operator,
        "Tool-hook rules as a JSON array of { effect, tool, args, labels }. Globs only.",
        ApprovalTier.Tier2, validate: CheckRules);

    /// <summary><c>toolhooks.hook_timeout_ms</c>: how long one hook has to answer. Running out of time is a denial.</summary>
    public static readonly SettingKey<int> HookTimeoutMs = new(
        "toolhooks.hook_timeout_ms", 2000, SettingScope.Install, SettingRole.Operator,
        "Milliseconds one tool hook has to answer (100 to 30000). Running out of time denies the call.",
        validate: CheckTimeout);

    /// <summary>Every tool-hook setting key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Mode, Rules, HookTimeoutMs];

    /// <summary>The wire name of a mode.</summary>
    public static string ToWire(ToolHookMode mode) => mode switch
    {
        ToolHookMode.Plan => "plan",
        ToolHookMode.AskAll => "ask-all",
        _ => "normal",
    };

    /// <summary>Parses a wire name; null when it is not one of the three.</summary>
    public static ToolHookMode? ParseMode(string? wire) => wire switch
    {
        "normal" => ToolHookMode.Normal,
        "plan" => ToolHookMode.Plan,
        "ask-all" => ToolHookMode.AskAll,
        _ => null,
    };

    private static string? CheckMode(string value) =>
        ParseMode(value) is null ? $"'toolhooks.mode' must be normal, plan or ask-all; got '{value}'." : null;

    private static string? CheckRules(string value)
    {
        try
        {
            HookRule.ParseList(value);
            return null;
        }
        catch (FormatException ex)
        {
            return "'toolhooks.rules' is invalid: " + ex.Message;
        }
    }

    private static string? CheckTimeout(int value) =>
        value is >= HookTimeoutMinMs and <= HookTimeoutMaxMs
            ? null
            : $"'toolhooks.hook_timeout_ms' must be between {HookTimeoutMinMs} and {HookTimeoutMaxMs}; got {value}.";
}

/// <summary>The tool-hook module's contribution to the settings registry. The host registers it.</summary>
public sealed class ToolHookSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ToolHookSettings.All;
}
