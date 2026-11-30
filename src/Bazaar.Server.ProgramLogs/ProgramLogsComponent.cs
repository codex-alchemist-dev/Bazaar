using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// The program log file sink, its verbosity policy and the write pipeline (doc 81 section 6, Annales side) as a Bazaar Component.
/// The root is <c>Bazaar:ProgramLogs:RootPath</c> when set, else a <c>logs</c> folder under <c>Bazaar:Host:DataRoot</c>, so the logs
/// never sit in a working directory (doc 81 section 6.4). Program logs are never written to the audit log (doc 81 section 5): this
/// component has no audit dependency.
/// <para>Not built yet, so not registered here (doc 81 sections 6.4 to 6.10): the start-up guard for unsafe roots, the sidecar index,
/// the <c>ILogger</c> provider, the emergency file, verbosity leases, the live tail and the retention sweep.</para>
/// </summary>
public sealed class ProgramLogsComponent : ICdaxModule
{
    /// <summary>Configuration section for program log settings (doc 81 section 6.11).</summary>
    public const string SectionName = "Bazaar:ProgramLogs";

    /// <summary>The host's data root. The host requires it for every install, so the log folder always has a home.</summary>
    public const string DataRootKey = "Bazaar:Host:DataRoot";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "program-logs",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:program-logs"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        var root = section["RootPath"] is { Length: > 0 } explicitRoot
            ? explicitRoot
            : Path.Combine(
                configuration[DataRootKey] is { Length: > 0 } dataRoot
                    ? dataRoot
                    : throw new InvalidOperationException($"{DataRootKey} is required to place program logs."),
                "logs");
        var minimum = section["GlobalMinimum"] is { Length: > 0 } text
            ? Enum.TryParse(text, ignoreCase: false, out ProgramLogLevel parsed)
                ? parsed
                : throw new InvalidOperationException($"{SectionName}:GlobalMinimum '{text}' is not a program log level.")
            : ProgramLogLevel.Information;
        var options = new ProgramLogsOptions(root, minimum);

        services.TryAddSingleton(options);
        services.TryAddSingleton(new LogVerbosityPolicy(options.GlobalMinimum));
        services.TryAddSingleton(new RedactionPipeline());
        services.TryAddSingleton<IProgramLogFileSink, DayFileProgramLogSink>();
        services.TryAddSingleton<ProgramLogPipeline>();
    }
}
