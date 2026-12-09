using Bazaar.Contracts.Coding;
using Bazaar.Server.Coding.Checks;
using Bazaar.Server.CodingStore;

namespace Bazaar.Server.Verification;

/// <summary>
/// Runs the <see cref="IVerificationGate"/> on a pull request and writes the server's own check run (doc 17: results go to
/// <c>check_runs</c>; agent reports are data). The verdict comes from what the gate observed. A gate that throws, times out or cannot
/// clone is recorded as <c>error</c>, never as a pass.
/// </summary>
public sealed class PullRequestVerifier(
    IVerificationGate gate,
    ICheckRunStore store,
    VerificationOptions settings,
    TimeProvider clock) : IPullRequestVerifier
{
    private const string _buildTool = "build";

    /// <inheritdoc />
    public async Task<PullRequestVerificationResult> VerifyAsync(PullRequestVerificationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var work = Path.Combine(
            string.IsNullOrWhiteSpace(settings.WorkRoot) ? Path.Combine(Path.GetTempPath(), "bazaar-verify") : settings.WorkRoot,
            Guid.NewGuid().ToString("N"));

        GateReport report;
        string verdict;
        try
        {
            if (request.PreflightFailure is not null)
            {
                // Nothing was cloned or built; the run is an error and the reason is the operator's to read in the log.
                throw new InvalidOperationException(request.PreflightFailure);
            }

            report = await gate.RunAsync(
                new GateRequest(request.RepoPath, request.BaseRef, request.HeadRef, work, settings.BuildExecutable, [.. settings.BuildArguments], settings.BuildTimeout,
                    Credential: request.Credential, ExtraFetchRefs: request.ExtraFetchRefs),
                ct).ConfigureAwait(false);
            verdict = report.Passed
                ? CheckVerdict.Pass
                : report.Commands.Any(c => c.TimedOut) ? CheckVerdict.Error : CheckVerdict.Fail;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The clone, the checkout or the build could not even run: that is an error, not a fail and never a pass.
            report = new GateReport(
                [new GateFinding(GateCheckKind.CleanBuild, GateSeverity.Fail, $"The gate could not run: {ex.GetType().Name}")],
                [], 0, 0, 0, 0, string.Empty, string.Empty);
            verdict = CheckVerdict.Error;
        }
        finally
        {
            TryDelete(work);
        }

        var build = report.Commands.Count > 0 ? report.Commands[0] : null;
        var flags = report.Flags?.Select(f => f.Code).ToList() ?? [];
        if (report.Findings.Any(f => f.Check == GateCheckKind.TestCount && f.Severity == GateSeverity.Fail))
        {
            flags.Add(FlagCodes.TestCountDropped);
        }

        var record = new CheckRunRecord(
            Guid.NewGuid(),
            report.HeadCommit.Length > 0 ? report.HeadCommit : request.HeadRef,
            report.BaseCommit.Length > 0 ? report.BaseCommit : null,
            build is { TimedOut: false } ? build.ExitCode : null,
            null,
            null,
            null,
            verdict == CheckVerdict.Error && report.BaseCommit.Length == 0 ? null : report.BaseTestCount,
            [.. flags.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            clock.GetUtcNow(),
            verdict,
            new Dictionary<string, int?>(StringComparer.Ordinal) { [_buildTool] = build is { TimedOut: false } ? build.ExitCode : null });

        // No recorded row, no verdict: a failed append propagates so the event is delivered again.
        await store.AppendAsync(record, ct).ConfigureAwait(false);
        return new PullRequestVerificationResult(record.Id, record.Commit, verdict, report);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temporary clone.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temporary clone.
        }
    }
}
