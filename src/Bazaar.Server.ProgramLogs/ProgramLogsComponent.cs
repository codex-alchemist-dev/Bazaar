using Bazaar.Server.Modules.Health;
using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// The program logs feature (doc 81 section 6): an <c>ILogger</c> provider that queues entries, and a background writer that appends
/// them through the Annales pipeline to day-rotated files under <c>&lt;Bazaar:Host:DataRoot&gt;/logs</c>, in UTC. Only the file sink is
/// built. Without a data root the feature is off: nothing is registered, and one line goes to standard error. Building the graph never throws.
/// </summary>
public sealed class ProgramLogsComponent : ICdaxModule
{
    /// <summary>The host's data root key. The log root is a <c>logs</c> folder under it.</summary>
    public const string DataRootKey = "Bazaar:Host:DataRoot";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "program-logs",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:program-logs"],
        Description: "Day-rotated program log files under the data root, written from ILogger through a bounded buffer.",
        Tags: ["logging", "operations"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var root = ResolveRoot(configuration[DataRootKey]);
        if (root is null)
        {
            return;
        }

        var options = new ProgramLogsOptions(root);
        services.AddSingleton(options);
        services.AddSingleton<IProgramLogFileSink>(_ => new DayFileProgramLogSink(options));
        services.AddSingleton(_ => new ProgramLogBuffer(options.QueueCapacity, options.ReservedForErrors, Path.Combine(options.RootPath, "_emergency")));
        services.AddSingleton(sp => new ProgramLogPipeline(
            new LogVerbosityPolicy(options.GlobalMinimum),
            new RedactionPipeline([new SecretRedactionRule()]),
            sp.GetRequiredService<IProgramLogFileSink>()));
        services.AddSingleton<ILoggerProvider>(sp => new ProgramLogLoggerProvider(
            sp.GetRequiredService<ProgramLogBuffer>(),
            options.GlobalMinimum));
        services.AddSingleton<ProgramLogWriterService>();
        services.AddHostedService(sp => sp.GetRequiredService<ProgramLogWriterService>());
    }

    /// <summary>Returns the absolute log root, or null when the feature must be off (and says so once on standard error).</summary>
    private static string? ResolveRoot(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            Console.Error.WriteLine($"program-logs: {DataRootKey} is not set, so program log files are off for this start.");
            return null;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(dataRoot, "logs"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"program-logs: {DataRootKey} is not a usable path, so program log files are off for this start.");
            return null;
        }
    }
}
