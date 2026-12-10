using Bazaar.Components.ManagedPostgres;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.DatabaseConnection;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Database;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host migrate</c> (doc 03 startup, doc 04). Reads the same host configuration as the service (<see cref="HostConfigurationSetup"/>), takes the instance lock so it
/// cannot race a running host, applies pending migrations and exits. Returns 0 on success and 1 when refused or failed.
/// </summary>
public static class MigrateSubcommand
{
    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        // The same sources as the service, so migrate reads the settings and the install set the host reads and applies the migrations it expects.
        configuration ??= HostConfigurationSetup.Build(args);

        var options = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
        var kekOptions = configuration.GetSection(KekHostOptions.SectionName).Get<KekHostOptions>() ?? new KekHostOptions();
        var validations = new[] { BazaarHostOptionsValidator.For(configuration).Validate(null, options), new KekHostOptionsValidator().Validate(null, kekOptions) };
        var failures = validations.Where(result => result.Failed).SelectMany(result => result.Failures ?? []).ToList();
        if (failures.Count > 0)
        {
            await output.WriteLineAsync($"migrate refused: {string.Join(' ', failures)}", ct);
            return 1;
        }

        HostConnectionLease lease;
        try
        {
            lease = await OperatorDatabase.AcquireAsync(configuration, ct, HostConnectionRole.Owner);
        }
        catch (SecretResolutionException ex)
        {
            await output.WriteLineAsync($"migrate refused: {ex.Message}", ct);
            return 1;
        }
        catch (DataVolumeRefusedException ex)
        {
            await output.WriteLineAsync($"migrate refused: {ex.Message}", ct);
            return DataVolumeRefusedException.ExitCode;
        }

        await using var _ = lease;
        var connectionString = lease.ConnectionString;

        var provider = HostDatabaseProviders.Resolve();
        await using var database = new HostDatabaseConnection(new FixedConnectionSource(connectionString), provider);
        await using var instanceLock = provider.CreateInstanceLock(database);
        try
        {
            if (!await instanceLock.TryAcquireAsync(ct))
            {
                await output.WriteLineAsync("migrate refused: another Bazaar.Server instance holds the instance lock; stop it first.", ct);
                return 1;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException && StartupFailure.TryDescribe(ex, out var line))
        {
            // One safe line (no connection string, no stack trace) and a non-zero exit instead of an unhandled exception.
            await output.WriteLineAsync($"migrate refused: {line}", ct);
            return 1;
        }

        var migrated = await MigrateCommand.RunAsync(
            connectionString,
            HostMigrations.Source(),
            MigrateCommand.CurrentProvider(),
            output,
            components: HostComponents.All.Select(c => c.Manifest),
            isEnabled: manifest => CdaxModuleRegistration.IsEnabled(configuration, manifest),
            ct: ct);

        // Managed mode only: the owner gives the application role's group access to what the migrations left unaddressed (doc 42 section 6.8).
        // An External database is the operator's own, and its grants are the operator's.
        if (migrated == 0 && BazaarHostOptionsValidator.IsManagedDatabase(configuration))
        {
            await ApplicationRoleProvisioner.GrantUnaddressedAsync(connectionString, ct);
            await output.WriteLineAsync("granted data access to bazaar_app on objects no migration addressed", ct);
        }

        return migrated;
    }

    private sealed class FixedConnectionSource(string connectionString) : IHostConnectionSource
    {
        public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new HostConnectionLease(connectionString));
    }
}
