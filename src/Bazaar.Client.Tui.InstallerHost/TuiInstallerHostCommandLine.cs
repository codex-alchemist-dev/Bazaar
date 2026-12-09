using Bazaar.Admin;
using Bazaar.Client.Tui.Installer;
using Bazaar.Server.Setup.Host;
using Cdax.Setup;

namespace Bazaar.Client.Tui.InstallerHost;

/// <summary>Everything the installer touches outside itself, so a test runs it whole with a scripted terminal and fake wiring.</summary>
public sealed record TuiInstallerHostEnvironment(
    ITerminal Terminal,
    TextReader Input,
    TextWriter Output,
    TextWriter Error,
    TerminalEnvironment TerminalEnvironment,
    IReadOnlyDictionary<string, string?> Variables,
    ITuiInstallerHostWiring Wiring,
    ISecretValueSource? Secrets = null);

/// <summary>
/// The installer program (doc 58 section 2a): the setup wizard, the full walkthrough every time, and nothing else. It refuses to run
/// once an owner exists, because the resident program (<c>bazaar-tui</c>) takes over after setup. It picks the view
/// (<see cref="TuiInstaller"/>), builds the pieces through <see cref="ITuiInstallerHostWiring"/>, and adds no setup logic.
/// </summary>
public static class TuiInstallerHostCommandLine
{
    /// <summary>Help was printed; a finished wizard returns its own setup exit code (0 when it applied).</summary>
    public const int Ok = 0;

    /// <summary>The wizard finished with the setup exit code (0 ok, 1 invalid input, 2 held, 3 apply failed and rolled back). A usage error also exits 2, as it did before the split.</summary>
    public const int UsageError = 2;

    /// <summary>An owner already exists: setup is complete, so the installer does nothing and says where to go next.</summary>
    public const int AlreadySetUp = 4;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TuiInstallerHostEnvironment host, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(host);

        var parsed = TuiInstallerHostArguments.Parse(args);
        if (parsed.Help)
        {
            host.Output.WriteLine(TuiInstallerHostArguments.Usage);
            return Ok;
        }

        if (parsed.Error is not null)
        {
            host.Error.WriteLine(parsed.Error);
            host.Error.WriteLine(TuiInstallerHostArguments.Usage);
            return UsageError;
        }

        if (await OwnerExistsAsync(host, ct).ConfigureAwait(false) == true)
        {
            host.Error.WriteLine("Setup is complete: an owner already exists on this server. Run bazaar-tui to open the server dashboard.");
            return AlreadySetUp;
        }

        return await InstallAsync(host, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The same owner check the resident program makes. True when an owner exists; false when none does or the database cannot be
    /// reached (the wizard then runs and its apply gate decides, since it refuses to apply without the durable audit store).
    /// </summary>
    private static async Task<bool?> OwnerExistsAsync(TuiInstallerHostEnvironment host, CancellationToken ct)
    {
        try
        {
            await using var ops = await host.Wiring.OpenOwnerCheckAsync(host.Variables, ct).ConfigureAwait(false);
            if (ops is null)
            {
                return null;
            }

            return await ops.OwnerExistsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The type only: a connection error can carry the connection string.
            host.Error.WriteLine("The server database could not be opened (" + exception.GetType().Name + ").");
            return null;
        }
    }

    private static async Task<int> InstallAsync(TuiInstallerHostEnvironment host, CancellationToken ct)
    {
        await using var wiring = await host.Wiring.OpenInstallAsync(host.Variables, ct).ConfigureAwait(false);
        var options = new TuiInstallerOptions(
            host.TerminalEnvironment,
            host.Terminal,
            ServerSetupWizard.SharedBackend(host.Variables, wiring.Gate, RegistrySetupSettingCatalog.Known),
            ServerSetupWizard.RunAsync,
            () => new ConsoleSetupPrompter(host.Input, host.Output, host.Secrets),
            SecretWriter: new UnavailableSecretWriter(),
            FullScreenHostFactory: TuiInstaller.TerminalGuiHostFactory());
        var run = await TuiInstaller.RunAsync(options, ct).ConfigureAwait(false);
        return run.Result.ExitCode;
    }
}
