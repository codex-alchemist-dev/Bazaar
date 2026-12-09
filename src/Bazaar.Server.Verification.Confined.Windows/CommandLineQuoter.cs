using System.Text;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>Builds one Windows command line from an executable and its arguments, so that <c>CommandLineToArgvW</c> and the C runtime read the arguments back unchanged.</summary>
internal static class CommandLineQuoter
{
    /// <summary>The command line for <paramref name="executable"/> and <paramref name="arguments"/>. Throws if one holds a NUL.</summary>
    internal static string Build(string executable, IEnumerable<string> arguments)
    {
        var line = new StringBuilder();
        Append(line, executable);
        foreach (var argument in arguments)
        {
            line.Append(' ');
            Append(line, argument);
        }

        return line.ToString();
    }

    private static void Append(StringBuilder line, string argument)
    {
        if (argument.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A command line argument holds a NUL character.", nameof(argument));
        }

        if (argument.Length > 0 && argument.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
        {
            line.Append(argument);
            return;
        }

        line.Append('"');
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                // Backslashes before a quote are doubled, and the quote itself is escaped.
                line.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                line.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        // Trailing backslashes sit before the closing quote, so they are doubled.
        line.Append('\\', backslashes * 2).Append('"');
    }
}
