using System.Data.Common;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Data.Migrations;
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

        configuration ??= new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("BAZAAR__")
            .Build();

        var subcommand = (IHostSubcommand)match;
        if (!CdaxModuleRegistration.IsEnabled(configuration, match.Manifest))
        {
            await output.WriteLineAsync($"{subcommand.Name} refused: the {match.Manifest.Id} component is switched off.".AsMemory(), ct);
            return 1;
        }

        try
        {
            var context = new HostSubcommandContext(output, configuration, new HostSubcommandDatabase(configuration));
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
internal sealed class HostSubcommandDatabase(IConfiguration configuration) : IHostSubcommandDatabase
{
    public async Task<DbDataSource> OpenCurrentAsync(CancellationToken ct)
    {
        var options = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
        var kekOptions = configuration.GetSection(KekHostOptions.SectionName).Get<KekHostOptions>() ?? new KekHostOptions();
        var validations = new[] { new BazaarHostOptionsValidator().Validate(null, options), new KekHostOptionsValidator().Validate(null, kekOptions) };
        var failures = validations.Where(result => result.Failed).SelectMany(result => result.Failures ?? []).ToList();
        if (failures.Count > 0)
        {
            throw new HostSubcommandRefusedException(string.Join(' ', failures));
        }

        var secrets = new ServiceCollection().AddBazaarSecrets().BuildServiceProvider().GetRequiredService<ISecretResolver>();
        var database = new DatabaseConnection(Microsoft.Extensions.Options.Options.Create(options), secrets, HostDatabaseProviders.Resolve());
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
