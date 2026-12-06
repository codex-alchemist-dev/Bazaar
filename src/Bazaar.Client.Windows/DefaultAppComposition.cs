using Bazaar.Client.DefaultApp.Windows;

namespace Bazaar.Client.Windows;

/// <summary>
/// Composes the Windows default-app registrar for the command-line actions (doc 28, "OS integration"). The registry and Settings
/// seams are the Windows implementations here; a plain launch, including a <c>bazaar://</c> hand-off, never touches the registry.
/// </summary>
internal static class DefaultAppComposition
{
    /// <summary>Runs the default-app action named in the arguments. Returns null when none is named.</summary>
    public static int? TryRun(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!WindowsDefaultAppCommandLine.IsAction(args))
        {
            return null;
        }

        WindowsDefaultAppRegistrar registrar;
        try
        {
            registrar = new WindowsDefaultAppRegistrar(
                new WindowsDefaultAppSettings { ExecPath = Environment.ProcessPath ?? string.Empty },
                new CurrentUserRegistryStore(),
                new ShellSettingsLauncher());
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine($"Bazaar: default-app registration refused: {e.Message}");
            return WindowsDefaultAppCommandLine.ExitNotOk;
        }

        return WindowsDefaultAppCommandLine.TryRunAsync(args, registrar, Console.Out, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }
}
