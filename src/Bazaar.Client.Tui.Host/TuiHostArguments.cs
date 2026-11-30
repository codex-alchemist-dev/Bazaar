namespace Bazaar.Client.Tui.Host;

/// <summary>
/// The parsed command line of the resident program (doc 58 section 2: the dashboard only). The installer is a separate program
/// (<c>bazaar-tui-installer</c>), so there is no mode word here. <see cref="Error"/> is set for an argument that is not understood.
/// </summary>
public sealed record TuiHostArguments(bool Help, string? Error = null)
{
    public static TuiHostArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (var arg in args)
        {
            switch (arg)
            {
                // The mode flags are read by TuiModeSelector from the same arguments; they are valid here and change nothing.
                case "--plain" or "--screen-reader":
                    break;
                case "-h" or "--help" or "help":
                    return new TuiHostArguments(Help: true);
                default:
                    return new TuiHostArguments(Help: false, Error: $"Unknown argument '{arg}'.");
            }
        }

        return new TuiHostArguments(Help: false);
    }

    public const string Usage =
        """
        bazaar-tui [--plain] [--screen-reader]

          the resident dashboard: server health, Kodo, logs, events and admin. It runs 24/7 after setup.
          Setup is done with bazaar-tui-installer. Until an owner exists this program refuses to start.
          --plain         plain text, no full-screen interface (also used when output is not a terminal, NO_COLOR is set or TERM=dumb)
          --screen-reader plain text, read in order

        Exit codes: 0 normal exit, 1 sign-in refused or abandoned, 2 usage error, server database unreachable, or setup not done,
        3 the dashboard crashed (the crash is recorded, and the program waits the bounded restart delay before it exits so a service
        manager that relaunches at once still relaunches no faster than that delay).
        """;
}
