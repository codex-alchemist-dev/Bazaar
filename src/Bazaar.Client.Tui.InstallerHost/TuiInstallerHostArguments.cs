namespace Bazaar.Client.Tui.InstallerHost;

/// <summary>The parsed command line of the installer. <see cref="Error"/> is set for an argument that is not understood.</summary>
public sealed record TuiInstallerHostArguments(bool Help, string? Error = null)
{
    public static TuiInstallerHostArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (var arg in args)
        {
            switch (arg)
            {
                // The view flags are read by TuiModeSelector from the same arguments; they are valid here and change nothing.
                case "--plain" or "--screen-reader":
                    break;
                case "-h" or "--help" or "help":
                    return new TuiInstallerHostArguments(Help: true);
                default:
                    return new TuiInstallerHostArguments(Help: false, Error: $"Unknown argument '{arg}'.");
            }
        }

        return new TuiInstallerHostArguments(Help: false);
    }

    public const string Usage =
        """
        bazaar-tui-installer [--plain] [--screen-reader]

          the server installer: the setup wizard, one question at a time, each with its safe default.
          It runs once, before the server's first start. After setup it refuses to run; use bazaar-tui.
          --plain         plain text, no full-screen interface (also used when output is not a terminal, NO_COLOR is set or TERM=dumb)
          --screen-reader plain text, read in order

        Exit codes: the setup exit code (0 ok, 1 invalid input, 2 held, 3 apply failed and rolled back), 2 also for a usage error,
        4 setup is already complete (an owner exists).
        """;
}
