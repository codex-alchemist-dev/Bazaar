using Bazaar.Server.DataVolume;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host enrol-code</c> (doc 32 section 5b): prints the one-time console code for the owner's first device. It is a
/// thin caller of <see cref="IEnrolCodeService"/>; the rules (no owner, owner already enrolled) live in the module. The code is
/// printed once, single use, valid 15 minutes. Returns 0 when a code was issued and 1 when refused. Run it on the server host.
/// </summary>
public static class EnrolCodeSubcommand
{
    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length != 0)
        {
            await output.WriteLineAsync("usage: enrol-code", ct);
            return 1;
        }

        // The same sources as the service and migrate, so a managed install's volume file and database mode are seen.
        configuration ??= HostConfigurationSetup.Build(args);

        try
        {
            await using var lease = await OperatorDatabase.AcquireAsync(configuration, ct);
            return await EnrolCodeCommand.RunAsync(lease.ConnectionString, output, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException)
        {
            await output.WriteLineAsync($"Enrolment code not issued: {ex.Message}", ct);
            return 1;
        }
        catch (DataVolumeRefusedException ex)
        {
            await output.WriteLineAsync($"Enrolment code not issued: {ex.Message}", ct);
            return DataVolumeRefusedException.ExitCode;
        }
    }
}
