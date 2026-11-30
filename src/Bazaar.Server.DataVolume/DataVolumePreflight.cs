using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Startup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.DataVolume;

/// <summary>
/// The early data volume check (doc 63 sections 5 and 8). It runs before the service graph is built, so a refusal is one line and
/// exit code 78 instead of an unhandled exception from deep inside the graph. Fail closed: a host without a boot root is refused unless
/// the audited development opt-out applies, and a doc 63 install whose KEK cannot be opened is refused. Nothing is created here.
/// </summary>
/// <param name="openExistingKek">Opens the existing KEK (never creates it) and returns what must be disposed; the host supplies its OS providers. Null skips the KEK check.</param>
public sealed class DataVolumePreflight(Func<IConfiguration, IDisposable?>? openExistingKek = null) : IStartupPreflight
{
    /// <inheritdoc />
    public string Name => "data-volume";

    /// <summary>True when host configuration names a boot root, so the install follows doc 63.</summary>
    public static bool HasBootRoot(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return !string.IsNullOrWhiteSpace(configuration[DataVolumeOptions.BootRootKey]);
    }

    /// <inheritdoc />
    public int Run(IConfiguration configuration, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        if (!HasBootRoot(configuration))
        {
            if (DataVolumeDevOptOut.IsAllowed(configuration))
            {
                return 0;
            }

            return Refuse(output, DataVolumeDevOptOut.Refusal(configuration));
        }

        try
        {
            openExistingKek?.Invoke(configuration)?.Dispose();
            return 0;
        }
        catch (KekMissingException e)
        {
            return Refuse(output, new DataVolumeRefusedException(DataVolumeRefusal.NotInitialised, e.Message, e));
        }
    }

    private static int Refuse(TextWriter output, DataVolumeRefusedException refusal)
    {
        output.WriteLine($"Data volume check refused the start ({refusal.Code}): {refusal.Message}");
        return DataVolumeRefusedException.ExitCode;
    }
}
