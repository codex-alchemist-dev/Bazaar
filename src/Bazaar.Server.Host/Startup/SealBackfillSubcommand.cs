using Bazaar.Distribution;
using Bazaar.Host.Subcommands;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.DatabaseConnection;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host storage seal-backfill ...</c> (doc 63 section 9, PROPOSED). Wiring only: it opens the database the same way
/// <c>migrate</c> and the other operator commands do, opens the existing KEK (never creates one), collects the feature modules' backfill specs
/// from the distribution manifest (entries with the role <c>column-backfill</c>) and hands everything to <see cref="SealBackfillCommand"/>.
/// </summary>
public static class SealBackfillSubcommand
{
    /// <summary>The role of the distribution entries that contribute backfill specs.</summary>
    public const string ContributorRole = "column-backfill";

    /// <summary>Runs the command with the arguments after <c>storage seal-backfill</c>; returns the process exit code.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        configuration ??= HostConfigurationSetup.Build([]);

        try
        {
            var manifest = DistributionManifest.ReadEmbedded(typeof(HostComponents).Assembly, HostComponents.ManifestResource);
            var contributors = DistributionLoader.LoadRole<IColumnBackfillContributor>(manifest, ContributorRole).Select(m => m.Instance).ToList();
            var dataSource = await new HostSubcommandDatabase(configuration, HostConnectionRole.Owner).OpenCurrentAsync(ct);
            await using (dataSource)
            {
                var kek = KekComponent.OpenExisting(configuration, HostKekProviders.All);
                try
                {
                    using var services = SealBackfillServices.Create(dataSource, kek, configuration, contributors);
                    return await SealBackfillCommand.RunAsync(args, output, services, ct);
                }
                finally
                {
                    (kek as IDisposable)?.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is HostSubcommandRefusedException or KekMissingException or InvalidOperationException or DistributionException)
        {
            await output.WriteLineAsync($"storage seal-backfill refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }
}
