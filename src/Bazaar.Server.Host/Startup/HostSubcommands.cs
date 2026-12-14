using System.Data.Common;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.DatabaseConnection;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets;
using Cdax.Core.Hosting;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Dispatches the operator commands components contribute through <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// The host names no feature subcommand: it finds them through the distribution list, like the bootstrap port.
/// </summary>
public static class HostSubcommands
{
    /// <summary>
    /// Runs the subcommand the first argument names. Returns null when no contributed subcommand has that name, so the host starts normally.
    /// A subcommand of a switched-off component answers with one line and exit code 1.
    /// </summary>
    public static async Task<int?> TryRunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Length == 0)
        {
            return null;
        }

        var match = HostComponents.All
            .Where(component => component is IHostSubcommand)
            .FirstOrDefault(component => ((IHostSubcommand)component).Name.Equals(args[0], StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return null;
        }

        // The same sources as the service (HostConfigurationSetup): the plain Bazaar__Section__Key variables, the install set, and the volume
        // and KEK host configuration. A narrower set made a command read Managed database mode as off under the service's own environment.
        configuration ??= HostConfigurationSetup.Build([]);

        var subcommand = (IHostSubcommand)match;
        if (!CdaxModuleRegistration.IsEnabled(configuration, match.Manifest))
        {
            await output.WriteLineAsync($"{subcommand.Name} refused: module not installed (the {match.Manifest.Id} component is switched off).".AsMemory(), ct);
            return 1;
        }

        try
        {
            // Disposed when the command ends, so a managed cluster this command started is stopped with it.
            await using var database = new HostSubcommandDatabase(configuration);
            var context = new HostSubcommandContext(output, configuration, database, HostComponents.All);
            return await subcommand.RunAsync(context, args[1..], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One line with the name only: exception text can carry a connection string.
            await output.WriteLineAsync($"{subcommand.Name} failed ({ex.GetType().Name}).".AsMemory(), ct);
            return 1;
        }
    }
}

/// <summary>The host's pre-module database for a subcommand: validated options, the resolved secret and a schema that matches this build.</summary>
internal sealed class HostSubcommandDatabase(IConfiguration configuration, HostConnectionRole role = HostConnectionRole.Application) : IHostSubcommandDatabase, IAsyncDisposable
{
    private HostDatabaseConnection? _database;
    private HostConnectionLease? _toolLease;

    public async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        if (_toolLease is { } lease)
        {
            await lease.DisposeAsync();
        }
    }

    /// <summary>
    /// The owner connection (the cluster superuser, doc 42 section 6.4): this string goes to a tool with its own connection (<c>pg_basebackup</c> needs
    /// the replication right, <c>pg_switch_wal()</c> needs a superuser), which the application role the serving host uses does not hold.
    /// </summary>
    public async Task<string> ResolveConnectionStringAsync(CancellationToken ct)
    {
        ValidateOptions();
        try
        {
            _toolLease = await OperatorDatabase.AcquireAsync(configuration, ct, HostConnectionRole.Owner);
        }
        catch (SecretResolutionException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }
        catch (DataVolumeRefusedException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }

        return _toolLease.ConnectionString;
    }

    private void ValidateOptions()
    {
        var options = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
        var kekOptions = configuration.GetSection(KekHostOptions.SectionName).Get<KekHostOptions>() ?? new KekHostOptions();
        var validations = new[] { BazaarHostOptionsValidator.For(configuration).Validate(null, options), new KekHostOptionsValidator().Validate(null, kekOptions) };
        var failures = validations.Where(result => result.Failed).SelectMany(result => result.Failures ?? []).ToList();
        if (failures.Count > 0)
        {
            throw new HostSubcommandRefusedException(string.Join(' ', failures));
        }
    }

    public async Task<DbDataSource> OpenCurrentAsync(CancellationToken ct)
    {
        ValidateOptions();

        HostConnectionLease lease;
        try
        {
            lease = await OperatorDatabase.AcquireAsync(configuration, ct, role);
        }
        catch (SecretResolutionException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }
        catch (DataVolumeRefusedException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }

        // The data source it returns outlives this call, as before, so the lease (which would stop a cluster this command started) is held for the process.
        var database = _database = new HostDatabaseConnection(new LeaseSource(lease), HostDatabaseProviders.Resolve());
        try
        {
            await new MigrationSchemaGate(database, HostDatabaseProviders.Resolve(), configuration).EnsureCurrentAsync(ct);
            return await database.GetAsync(ct);
        }
        catch (SecretResolutionException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }
        catch (SchemaVersionException ex)
        {
            throw new HostSubcommandRefusedException(ex.Message, ex);
        }
    }
}
