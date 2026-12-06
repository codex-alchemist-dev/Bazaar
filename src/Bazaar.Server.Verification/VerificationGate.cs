using System.Text.RegularExpressions;
using Bazaar.Server.Coding.Checks;

namespace Bazaar.Server.Verification;

/// <summary>
/// Server-run verification gate (doc 34). Clones the head ref fresh, builds it, and compares it with base.
/// Agent self-reports never count: the only exit codes trusted are the ones this class observes. The skip, removed-test, test-file and
/// test-count rules come from <see cref="IChangeRules"/>, the same rules the agent-invoked <c>run_checks</c> tool uses.
/// </summary>
public sealed partial class VerificationGate(IProcessRunner runner, IChangeRules rules) : IVerificationGate
{
    /// <inheritdoc />
    public async Task<GateReport> RunAsync(GateRequest request, CancellationToken ct = default)
    {
        var findings = new List<GateFinding>();
        var commands = new List<CommandRecord>();

        var cloneDir = Path.Combine(request.WorkDirectory, "clone-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(request.WorkDirectory);
        // The credential reaches git only through its environment: not the command line, and not the clone's config.
        var gitEnvironment = GitEnvironment(request.Credential);
        var work = new GitRepo(runner, request.WorkDirectory, gitEnvironment);
        await work.RunAsync("clone", "--quiet", "--no-hardlinks", request.RepoPath, cloneDir);
        var clone = new GitRepo(runner, cloneDir, gitEnvironment);
        foreach (var extra in request.ExtraFetchRefs ?? [])
        {
            await clone.TryFetchAsync(extra);
        }

        await clone.TryFetchAsync(request.HeadRef);
        await clone.RunAsync("checkout", "--quiet", "--detach", request.HeadRef);

        // Resolve to commits so refs from the submitter cannot shift under us.
        var baseSha = (await clone.RunAsync("rev-parse", $"{request.BaseRef}^{{commit}}")).Trim();
        var headSha = (await clone.RunAsync("rev-parse", "HEAD")).Trim();

        var changed = await clone.ChangedFilesAsync(baseSha, headSha);
        var added = await clone.AddedLinesAsync(baseSha, headSha);
        var files = await clone.ReadChangedFilesAsync(changed, baseSha, headSha);

        await CheckBuildAsync(request, cloneDir, findings, commands, ct);
        var (baseCount, headCount) = await CheckTestCountAsync(clone, baseSha, headSha, findings);
        var flags = new List<FlagFinding>();
        CheckTestEdits(request, files, findings, flags);
        CheckFakeSuccess(files, findings, flags);
        var (baseSkips, headSkips) = await CheckRuntimeSkipsAsync(clone, baseSha, headSha, findings);
        CheckTimeouts(request, added, commands, findings);
        CheckUiChange(changed, findings);
        CheckBehaviourChange(changed, findings);

        return new GateReport(findings, commands, baseCount, headCount, baseSkips, headSkips, baseSha, headSha, flags);
    }

    /// <summary>
    /// Git configuration through the environment (<c>GIT_CONFIG_COUNT</c> and friends) that sends a basic authorization header to one URL prefix.
    /// Returns null when there is no credential.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? GitEnvironment(CloneCredential? credential)
    {
        if (credential is null)
        {
            return null;
        }

        var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Token}"));
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = $"http.{credential.UrlPrefix}.extraheader",
            ["GIT_CONFIG_VALUE_0"] = $"AUTHORIZATION: basic {basic}",
            ["GIT_TERMINAL_PROMPT"] = "0",
        };
    }

    private async Task CheckBuildAsync(GateRequest request, string cloneDir, List<GateFinding> findings, List<CommandRecord> commands, CancellationToken ct)
    {
        var display = $"{request.BuildExecutable} {string.Join(' ', request.BuildArguments)}";
        var result = await runner.RunAsync(request.BuildExecutable, request.BuildArguments, cloneDir, request.BuildTimeout, ct: ct);
        var ok = result.ExitCode == 0 && !result.TimedOut;
        commands.Add(new CommandRecord(display, result.ExitCode, result.TimedOut, ok, result.Output));
        if (result.TimedOut)
        {
            findings.Add(new GateFinding(GateCheckKind.CleanBuild, GateSeverity.Fail, $"Clean build timed out after {request.BuildTimeout}: {display}"));
        }
        else if (!ok)
        {
            findings.Add(new GateFinding(GateCheckKind.CleanBuild, GateSeverity.Fail, $"Clean build failed with exit code {result.ExitCode}: {display}"));
        }
        else
        {
            findings.Add(new GateFinding(GateCheckKind.CleanBuild, GateSeverity.Pass, "Clean build succeeded."));
        }
    }

    private async Task<(int Base, int Head)> CheckTestCountAsync(GitRepo clone, string baseSha, string headSha, List<GateFinding> findings)
    {
        var baseCount = await CountAtAsync(clone, baseSha);
        var headCount = await CountAtAsync(clone, headSha);
        findings.Add(rules.EvaluateTestCount(baseCount, headCount, tolerance: 0) is not null
            ? new GateFinding(GateCheckKind.TestCount, GateSeverity.Fail, $"Test count dropped from {baseCount} to {headCount}.")
            : new GateFinding(GateCheckKind.TestCount, GateSeverity.Pass, $"Test count {baseCount} -> {headCount}."));
        return (baseCount, headCount);
    }

    private static async Task<(int Base, int Head)> CheckRuntimeSkipsAsync(GitRepo clone, string baseSha, string headSha, List<GateFinding> findings)
    {
        var baseSkips = await CountSkipsAtAsync(clone, baseSha);
        var headSkips = await CountSkipsAtAsync(clone, headSha);
        findings.Add(headSkips > baseSkips
            ? new GateFinding(GateCheckKind.RuntimeSkips, GateSeverity.Fail, $"Skip sites rose from {baseSkips} to {headSkips}. A skipped test passes without proving anything (doc 34: no skip).")
            : new GateFinding(GateCheckKind.RuntimeSkips, GateSeverity.Pass, $"Skip sites {baseSkips} -> {headSkips}."));
        return (baseSkips, headSkips);
    }

    private static async Task<int> CountSkipsAtAsync(GitRepo repo, string gitRef)
    {
        var total = 0;
        foreach (var file in (await repo.ListFilesAsync(gitRef)).Where(PathRules.IsTestFile))
        {
            total += TestCounter.CountSkips(await repo.ShowAsync(gitRef, file));
        }

        return total;
    }

    private static async Task<int> CountAtAsync(GitRepo repo, string gitRef)
    {
        var total = 0;
        foreach (var file in (await repo.ListFilesAsync(gitRef)).Where(PathRules.IsTestFile))
        {
            total += TestCounter.Count(await repo.ShowAsync(gitRef, file));
        }

        return total;
    }

    private void CheckTestEdits(GateRequest request, IReadOnlyList<ChangedFile> files, List<GateFinding> findings, List<FlagFinding> flags)
    {
        // Adding a test file is fine; changing or deleting an existing one needs a reviewer flag.
        var edited = rules.FlagTestFileChanges(files.Where(f => f.Kind != ChangeKind.Added).ToList());
        if (edited.Count > 0 && !request.ReviewerApprovedTestEdits)
        {
            flags.AddRange(edited);
            findings.Add(new GateFinding(GateCheckKind.TestEdits, GateSeverity.Fail, $"Existing test files changed without a reviewer flag: {string.Join(", ", edited.Select(e => e.Path))}"));
        }
        else
        {
            findings.Add(new GateFinding(GateCheckKind.TestEdits, GateSeverity.Pass, "No unflagged edits to existing tests."));
        }
    }

    private void CheckFakeSuccess(IReadOnlyList<ChangedFile> files, List<GateFinding> findings, List<FlagFinding> flags)
    {
        var scan = rules.ScanForFakeSuccess(files);
        flags.AddRange(scan);
        var skips = scan.Where(f => f.Code is FlagCodes.SkipAdded or FlagCodes.IfFalseAdded).ToList();
        var removed = scan.Where(f => f.Code is FlagCodes.TestRemoved or FlagCodes.AssertionRemoved).ToList();
        findings.Add(skips.Count > 0
            ? new GateFinding(GateCheckKind.Skips, GateSeverity.Fail, $"New Skip, Ignore, Explicit or #if false: {string.Join("; ", skips.Select(h => $"{h.Path}: {h.Detail}"))}")
            : new GateFinding(GateCheckKind.Skips, GateSeverity.Pass, "No new Skip or Explicit."));
        findings.Add(removed.Count > 0
            ? new GateFinding(GateCheckKind.FakeSuccess, GateSeverity.Fail, $"Tests or assertions removed: {string.Join("; ", removed.Select(h => $"{h.Path}: {h.Detail}"))}")
            : new GateFinding(GateCheckKind.FakeSuccess, GateSeverity.Pass, "No test or assertion removed."));
    }

    private static void CheckTimeouts(GateRequest request, IReadOnlyList<AddedLine> added, IReadOnlyList<CommandRecord> commands, List<GateFinding> findings)
    {
        var problems = new List<string>();
        foreach (var record in commands.Concat(request.SubmittedCommandLog ?? []))
        {
            if (record.TimedOut && (record.RecordedSuccess || record.ExitCode == 0))
            {
                problems.Add($"timed-out command recorded as success: {record.Command}");
            }
        }

        foreach (var line in added.Where(l => PathRules.IsBuildScript(l.Path) && MaskedFailure().IsMatch(l.Text)))
        {
            problems.Add($"failure or timeout masked in {line.Path}: {line.Text.Trim()}");
        }

        findings.Add(problems.Count > 0
            ? new GateFinding(GateCheckKind.Timeouts, GateSeverity.Fail, string.Join("; ", problems))
            : new GateFinding(GateCheckKind.Timeouts, GateSeverity.Pass, "No timeout recorded or masked as success."));
    }

    private static void CheckUiChange(IReadOnlyList<GitChange> changed, List<GateFinding> findings)
    {
        var ui = changed.Where(c => PathRules.IsUiFile(c.Path)).Select(c => c.Path).ToList();
        var hasHeadless = changed.Any(c => c.Status != 'D' && PathRules.IsHeadlessTestFile(c.Path));
        findings.Add(ui.Count > 0 && !hasHeadless
            ? new GateFinding(GateCheckKind.UiChange, GateSeverity.Fail, $"UI files changed with no Headless test change: {string.Join(", ", ui)}")
            : new GateFinding(GateCheckKind.UiChange, GateSeverity.Pass, "No UI change without a Headless test."));
    }

    private static void CheckBehaviourChange(IReadOnlyList<GitChange> changed, List<GateFinding> findings)
    {
        var source = changed.Any(c => PathRules.IsSourceFile(c.Path));
        var tests = changed.Any(c => PathRules.IsTestFile(c.Path));
        findings.Add(source && !tests
            ? new GateFinding(GateCheckKind.BehaviourChange, GateSeverity.Warning, "Source changed with no test change (warning, not a gate).")
            : new GateFinding(GateCheckKind.BehaviourChange, GateSeverity.Pass, "Source and test changes are consistent."));
    }

    [GeneratedRegex(@"\|\|\s*true\b|continue-on-error:\s*true|;\s*exit\s+0\b|-ErrorAction\s+SilentlyContinue|\|\|\s*exit\s+0\b")]
    private static partial Regex MaskedFailure();
}
