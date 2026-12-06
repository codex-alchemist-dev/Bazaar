using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Modules.Startup;

/// <summary>
/// An early start check a module exposes and the host runs generically, after configuration is read and before the service graph is
/// built (doc 03 start sequence, doc 63 section 5). It has no services: it sees configuration and the output writer only. A preflight
/// that refuses writes one line and returns a non-zero exit code; a preflight that throws also stops the start, so it fails closed.
/// </summary>
public interface IStartupPreflight
{
    /// <summary>Short name for diagnostics.</summary>
    string Name { get; }

    /// <summary>Returns 0 when the start may go on, otherwise the exit code after writing the refusal line to <paramref name="output"/>.</summary>
    int Run(IConfiguration configuration, TextWriter output);
}

/// <summary>Runs a list of <see cref="IStartupPreflight"/> in order and stops at the first refusal.</summary>
public static class StartupPreflights
{
    /// <summary>Returns 0 when every preflight passed, otherwise the first non-zero exit code.</summary>
    public static int Run(IEnumerable<IStartupPreflight> preflights, IConfiguration configuration, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(preflights);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        foreach (var preflight in preflights)
        {
            var code = preflight.Run(configuration, output);
            if (code != 0)
            {
                return code;
            }
        }

        return 0;
    }
}
