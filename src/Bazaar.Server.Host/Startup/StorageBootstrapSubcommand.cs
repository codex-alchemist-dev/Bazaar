using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host storage bootstrap --setup-plan &lt;file&gt;</c>: creates the data volume (and the KEK, if absent) a setup plan
/// asks for (doc 63 section 10, setup mechanics). This is setup, an explicit operator or installer command that exits when it is
/// done. The serving host never runs it: at start the host only mounts and verifies and never creates a key, volume or cluster
/// (doc 63 sections 3 and 5). It reads the plan named by <c>--setup-plan</c> or <c>BAZAAR_SETUP_PLAN</c>, the same file the apply reads later.
/// </summary>
/// <remarks>
/// A plan that cannot be read or is not valid is left to the apply, which reports it with the usual exit codes; nothing is
/// created from it. Wiring only: the work is in <see cref="StorageVolumeBootstrap"/>.
/// </remarks>
public static class StorageBootstrapSubcommand
{
    /// <summary>Runs the command with its arguments after <c>storage bootstrap</c>; returns the process exit code.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        configuration ??= new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddEnvironmentVariables("BAZAAR__")
            .AddCommandLine(args)
            .Build();

        if (SetupPlanStartOptions.FromConfiguration(configuration).PlanPath is null)
        {
            await output.WriteLineAsync("usage: storage bootstrap --setup-plan <file> (or BAZAAR_SETUP_PLAN)".AsMemory(), cancellationToken);
            return 64;
        }

        var result = await ExecuteAsync(configuration, output, cancellationToken: cancellationToken);
        return result.Outcome == StorageBootstrapOutcome.Refused ? result.ExitCode : 0;
    }

    /// <param name="createBootstrap">A seam for tests; the default is the real bootstrap for this OS.</param>
    public static async Task<StorageBootstrapResult> ExecuteAsync(
        IConfiguration configuration,
        TextWriter output,
        Func<IConfiguration, TextWriter, IStorageVolumeBootstrap>? createBootstrap = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);

        var notRequested = new StorageBootstrapResult(StorageBootstrapOutcome.NotRequested, 0, null, null);
        var planPath = SetupPlanStartOptions.FromConfiguration(configuration).PlanPath;
        if (planPath is null)
            return notRequested;

        string text;
        try
        {
            text = await File.ReadAllTextAsync(planPath, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return notRequested;
        }

        var loaded = BazaarSetupPlans.Load(text);
        if (loaded.Plan is null || loaded.ExitCode == SetupExitCode.InvalidInput)
            return notRequested;

        var bootstrap = (createBootstrap ?? ((config, writer) => CreateDefault(config, writer, loaded.Plan.Database.DataRoot)))(configuration, output);
        var result = await bootstrap.EnsureAsync(loaded.Plan, cancellationToken);
        switch (result.Outcome)
        {
            case StorageBootstrapOutcome.Refused:
                await output.WriteLineAsync($"setup storage refused: {result.Reason}: {result.Detail}".AsMemory(), cancellationToken);
                break;
            case StorageBootstrapOutcome.Created or StorageBootstrapOutcome.Unchanged:
                await output.WriteLineAsync($"setup storage: {result.Detail}".AsMemory(), cancellationToken);
                break;
        }

        return result;
    }

    private static StorageVolumeBootstrap CreateDefault(IConfiguration configuration, TextWriter output, string? planDataRoot)
    {
        var (operators, providers) = VolumePlatform.Create();

        // The cluster is created in Managed mode only, with the same options and password store the serving host uses.
        var settings = configuration.GetSection(ManagedPostgresOptions.SectionName).Get<ManagedPostgresOptions>() ?? new ManagedPostgresOptions();
        if (string.IsNullOrWhiteSpace(settings.DataRoot) && !string.IsNullOrWhiteSpace(planDataRoot))
            settings.DataRoot = planDataRoot;

        // The platform services (and the DPAPI store on Windows) are held for the life of the process, which exits when setup is done.
        var platform = DbSubcommand.PlatformServices(settings, configuration);
        var cluster = new PostgresClusterBootstrap(
            settings,
            new ProcessPostgresCommandRunner(),
            new SelectedManagedPasswordStore(platform.GetServices<IManagedPasswordStore>().ToList()),
            platform.GetService<IDataDirectoryAccessRestrictor>(),
            platform.GetService<IManagedRolePasswordStore>());
        return StorageVolumeBootstrap.Create(configuration, operators, providers, () => KekComponent.OpenOrCreate(configuration, HostKekProviders.All), output, cluster);
    }
}
