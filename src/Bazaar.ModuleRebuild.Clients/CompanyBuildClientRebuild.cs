using Bazaar.CompanyIdentity;
using Bazaar.Server.CompanyBuild;
using Bazaar.Server.CompanyBuild.Abstractions;
using Cdax.Core;

namespace Bazaar.ModuleRebuild;

/// <summary>The settings of the client rebuild step.</summary>
/// <param name="SourceRoot">The source tree the client heads are published from.</param>
/// <param name="IdentitySourceDirectory">The client source folder that receives the generated identity file.</param>
/// <param name="Targets">The client artifacts to build.</param>
/// <param name="MaxAttempts">Attempts per target.</param>
public sealed record ClientRebuildOptions(string SourceRoot, string IdentitySourceDirectory, IReadOnlyList<CompanyBuildTarget> Targets, int MaxAttempts = CompanyBuildRunner.DefaultMaxAttempts);

/// <summary>
/// Rebuilds the clients for the owner's new module set through the company build module (doc 37 section 4a): composes the plan
/// from the selection, runs every target and reports whether the set is complete. An incomplete set is a failed step and the
/// company build module marks its folder INCOMPLETE, so it is never published as finished.
/// </summary>
public sealed class CompanyBuildClientRebuild(
    IReadOnlyList<ComponentManifest> catalogue,
    CompanyServerIdentity identity,
    CompanyBuildOutputLayout layout,
    ClientRebuildOptions options,
    Func<CompanyBuildTarget, string, CancellationToken, Task> buildTarget,
    TimeProvider? timeProvider = null) : IClientRebuild
{
    /// <inheritdoc />
    public async Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var companyDirectory = Path.TrimEndingDirectorySeparator(layout.CompanyDirectory);
        var companyId = Path.GetFileName(companyDirectory);
        var outputRoot = Path.GetDirectoryName(companyDirectory) ?? companyDirectory;
        try
        {
            var plan = CompanyBuildComposer.Compose(catalogue, new CompanyBuildRequest(companyId, request.SelectedModuleIds));
            var report = await CompanyBuildPipeline.RunAsync(
                plan,
                identity,
                options.Targets,
                outputRoot,
                options.IdentitySourceDirectory,
                buildTarget,
                isSigned: false,
                options.MaxAttempts,
                timeProvider,
                clientModules: null,
                ct).ConfigureAwait(false);
            var failed = report.Targets.Where(t => !t.Report.Succeeded).Select(t => t.TargetId).ToArray();
            return report.Complete
                ? new ClientRebuildResult(true, $"{report.Targets.Count} client target(s) built in {report.OutputDirectory}")
                : new ClientRebuildResult(false, $"client build incomplete; failed: {string.Join(", ", failed)}");
        }
        catch (CompanyBuildException e)
        {
            return new ClientRebuildResult(false, e.Message);
        }
    }
}
