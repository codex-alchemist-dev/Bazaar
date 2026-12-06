using System.Globalization;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>
/// The default-app command-line actions for the Windows head. Each action is a flag. A <c>bazaar://</c> launch passes its URL as
/// the first argument, so no flag here can match one.
/// </summary>
public static class WindowsDefaultAppCommandLine
{
    /// <summary>Writes the registration.</summary>
    public const string RegisterFlag = "--register-default-app";

    /// <summary>Reads the status without changing anything.</summary>
    public const string StatusFlag = "--default-app-status";

    /// <summary>Removes the registration this module wrote.</summary>
    public const string UnregisterFlag = "--unregister-default-app";

    /// <summary>Opens the Default apps page in Settings.</summary>
    public const string OpenFlag = "--open-default-apps";

    /// <summary>Exit code for success.</summary>
    public const int ExitOk = 0;

    /// <summary>Exit code for a refusal or a failure.</summary>
    public const int ExitNotOk = 1;

    /// <summary>Runs the action named by the first matching flag. Returns null when no default-app flag is present.</summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="registrar">The registrar the action uses.</param>
    /// <param name="output">Where the message and guidance go.</param>
    /// <param name="ct">Cancels the run.</param>
    public static async Task<int?> TryRunAsync(IReadOnlyList<string> args, IDefaultAppRegistrar registrar, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(registrar);
        ArgumentNullException.ThrowIfNull(output);

        string? flag = ActionFlag(args);
        if (flag is null)
        {
            return null;
        }

        DefaultAppStatus status = flag switch
        {
            RegisterFlag => await registrar.RegisterAsync(ct).ConfigureAwait(false),
            UnregisterFlag => await registrar.UnregisterAsync(ct).ConfigureAwait(false),
            OpenFlag when registrar is WindowsDefaultAppRegistrar windows => await windows.OpenDefaultAppsAsync(ct).ConfigureAwait(false),
            OpenFlag => new DefaultAppStatus(DefaultAppState.Unavailable, "Opening Settings is not available for this registrar.", null),
            _ => await registrar.QueryAsync(ct).ConfigureAwait(false),
        };

        Print(status, output);
        return IsSuccess(flag, status.State) ? ExitOk : ExitNotOk;
    }

    /// <summary>True when the arguments name one of the default-app actions.</summary>
    public static bool IsAction(IReadOnlyList<string> args) => ActionFlag(args) is not null;

    private static string? ActionFlag(IReadOnlyList<string> args) =>
        args.FirstOrDefault(a => a is RegisterFlag or StatusFlag or UnregisterFlag or OpenFlag);

    /// <summary>Whether the state counts as success for the action. Status succeeds only when Bazaar is the default.</summary>
    internal static bool IsSuccess(string flag, DefaultAppState state) => flag switch
    {
        StatusFlag => state == DefaultAppState.Registered,
        _ => state != DefaultAppState.Unavailable,
    };

    private static void Print(DefaultAppStatus status, TextWriter output)
    {
        output.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1}", status.State, status.Message));
        if (status.Guidance is { Length: > 0 } guidance)
        {
            output.WriteLine(guidance);
        }
    }
}
