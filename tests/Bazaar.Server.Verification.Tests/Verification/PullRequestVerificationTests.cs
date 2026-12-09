using Bazaar.Contracts.Coding;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Verification.Rules;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Verification.Tests.Verification;

/// <summary>
/// A pull request event produces a server-recorded check run (doc 17 "Verification (server-side)": results go to check_runs, agent reports
/// are data). Real git in a temp repo, a fake build, an in-memory check run store.
/// </summary>
public sealed class PullRequestVerificationTests : IDisposable
{
    private static readonly string[] _identity = ["-c", "user.name=Gate Test", "-c", "user.email=gate@example.test", "-c", "commit.gpgsign=false"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-pr-verify-" + Guid.NewGuid().ToString("N"));
    private readonly string _repo;
    private readonly ProcessRunner _git = new();
    private readonly MemoryCheckRunStore _store = new();

    public PullRequestVerificationTests()
    {
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_repo);
        Git("init", "--quiet", "-b", "main");
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { }\n");
        Write("tests/Bazaar.Server.Tests/ThingTests.cs", "public class ThingTests\n{\n    [Fact]\n    public void A() { }\n}\n");
        Commit("base");
        Git("checkout", "--quiet", "-b", "feature");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task A_pull_request_event_records_a_passing_check_run_for_the_head_commit()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 1; }\n");
        Write("tests/Bazaar.Server.Tests/NewTests.cs", "public class NewTests\n{\n    [Fact]\n    public void B() { }\n}\n");
        var head = Commit("feature");
        var worker = Worker(buildExit: 0);

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        Assert.Equal(1, await worker.DrainAsync(TestContext.Current.CancellationToken));

        var row = Assert.Single(_store.Rows);
        Assert.Equal(head, row.Commit);
        Assert.Equal(CheckVerdict.Pass, row.Verdict);
        Assert.Equal(0, row.BuildExitCode);
        Assert.Equal(1, row.TestCountBase);
        Assert.NotNull(row.BaseCommit);
        Assert.Empty(row.Flags);
    }

    [Fact]
    public async Task A_failing_build_is_recorded_as_a_fail_with_the_observed_exit_code()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { }\n// BREAK_THE_BUILD\n");
        var head = Commit("feature");
        var worker = Worker(buildExit: 1);

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Equal(1, row.BuildExitCode);
    }

    [Fact]
    public async Task A_new_skip_and_a_dropped_test_count_are_recorded_as_flags()
    {
        Write("tests/Bazaar.Server.Tests/ThingTests.cs", "public class ThingTests\n{\n    [Fact(Skip = \"later\")]\n    public void A() { }\n}\n");
        var head = Commit("skip it");
        var worker = Worker(buildExit: 0);

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        Assert.Equal(CheckVerdict.Fail, row.Verdict);
        Assert.Contains(FlagCodesFor.SkipAdded, row.Flags);
        Assert.Contains(FlagCodesFor.TestFileChanged, row.Flags);
    }

    [Fact]
    public async Task A_redelivered_event_for_the_same_commit_does_not_record_a_second_run()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 2; }\n");
        var head = Commit("feature");
        var worker = Worker(buildExit: 0);

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        Assert.Single(_store.Rows);
    }

    [Fact]
    public async Task With_no_confined_runner_the_run_is_an_error_and_never_a_pass()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 3; }\n");
        var head = Commit("feature");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICheckRunStore>(_store);
        new VerificationComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var worker = provider.GetRequiredService<PullRequestVerificationWorker>();

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        Assert.Equal(CheckVerdict.Error, row.Verdict);
    }

    [Fact]
    public async Task The_clone_credential_reaches_git_only_through_its_environment()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 4; }\n");
        var head = Commit("feature");
        var worker = Worker(buildExit: 0, new FixedAuth(CloneCredentialResult.Available(new CloneCredential("https://example.test/", "x-access-token", "SECRET-TOKEN"))));

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CheckVerdict.Pass, Assert.Single(_store.Rows).Verdict);
        var gitCalls = _lastRunner!.Calls.Where(c => c.Arguments.Count > 0 && c.Environment is not null).ToList();
        Assert.NotEmpty(gitCalls);
        Assert.All(_lastRunner.Calls, c => Assert.DoesNotContain(c.Arguments, a => a.Contains("SECRET-TOKEN", StringComparison.Ordinal)));
        Assert.All(gitCalls, c => Assert.Equal("http.https://example.test/.extraheader", c.Environment!["GIT_CONFIG_KEY_0"]));
        Assert.Contains("basic ", gitCalls[0].Environment!["GIT_CONFIG_VALUE_0"], StringComparison.Ordinal);
        Assert.Equal("x-access-token:SECRET-TOKEN", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(gitCalls[0].Environment!["GIT_CONFIG_VALUE_0"][(gitCalls[0].Environment!["GIT_CONFIG_VALUE_0"].IndexOf("basic ", StringComparison.Ordinal) + 6)..])));
        Assert.DoesNotContain("SECRET-TOKEN", new CloneCredential("https://example.test/", "u", "SECRET-TOKEN").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_clone_credential_the_run_is_an_error_and_nothing_is_cloned()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 5; }\n");
        var head = Commit("feature");
        var worker = Worker(buildExit: 0, new FixedAuth(CloneCredentialResult.Unavailable("no verifier principal is configured")));

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        Assert.Equal(CheckVerdict.Error, row.Verdict);
        Assert.Empty(_lastRunner!.Calls);
    }

    [Fact]
    public async Task Extra_fetch_refs_are_fetched_so_a_head_outside_the_base_branches_can_be_checked_out()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 6; }\n");
        var head = Commit("pr head");
        Git("update-ref", "refs/pull/7/head", head);
        Git("checkout", "--quiet", "main");
        Git("branch", "-D", "feature");
        var worker = Worker(buildExit: 0);

        await worker.TriggerAsync(Event(head) with { ExtraFetchRefs = ["refs/pull/7/head"] }, TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        Assert.Equal(CheckVerdict.Pass, row.Verdict);
        Assert.Equal(head, row.Commit);
    }

    [Fact]
    public async Task A_passing_run_is_reported_to_the_acceptance_sink_with_the_check_run_id_and_the_pull_request_ref()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 7; }\n");
        var head = Commit("feature");
        var sink = new RecordingSink();
        var worker = Worker(buildExit: 0, acceptance: sink);

        await worker.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await worker.DrainAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(_store.Rows);
        var call = Assert.Single(sink.Calls);
        Assert.Equal("example/repo#7", call.PullRequestRef);
        Assert.Equal(row.Id, call.CheckRunId);
        Assert.Equal(CheckVerdict.Pass, call.Verdict);
    }

    [Fact]
    public async Task A_failing_run_is_not_reported_and_a_throwing_sink_never_fails_the_recorded_run()
    {
        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 8; }\n");
        var failingHead = Commit("feature");
        var sink = new RecordingSink();
        var failing = Worker(buildExit: 1, acceptance: sink);
        await failing.TriggerAsync(Event(failingHead), TestContext.Current.CancellationToken);
        await failing.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(CheckVerdict.Fail, Assert.Single(_store.Rows).Verdict);
        Assert.Empty(sink.Calls);

        Write("src/Bazaar.Server/Thing.cs", "namespace X; public class Thing { public int N => 9; }\n");
        var head = Commit("second");
        var throwing = Worker(buildExit: 0, acceptance: new RecordingSink { Throw = true });
        await throwing.TriggerAsync(Event(head), TestContext.Current.CancellationToken);
        await throwing.DrainAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, _store.Rows.Count);
        Assert.Equal(CheckVerdict.Pass, _store.Rows[^1].Verdict);
    }

    [Fact]
    public void The_component_has_a_manifest()
    {
        Assert.Equal("verification", VerificationComponent.ManifestDefinition.Id);
        Assert.Equal(ComponentKind.Feature, VerificationComponent.ManifestDefinition.Kind);
    }

    private GitPlusFakeBuild? _lastRunner;

    private PullRequestVerificationWorker Worker(int buildExit, IVerificationCloneAuth? auth = null, IAcceptanceVerdictSink? acceptance = null)
    {
        var options = new VerificationOptions { WorkRoot = Path.Combine(_root, "work"), BuildExecutable = "fake-build", BuildArguments = [], BuildTimeout = TimeSpan.FromSeconds(30), AllowUnconfinedRunner = true };
        var runner = _lastRunner = new GitPlusFakeBuild(_git, buildExit);
        var verifier = new PullRequestVerifier(new VerificationGate(runner, new ChangeRules()), _store, options, TimeProvider.System);
        return new PullRequestVerificationWorker(verifier, _store, options, NullLogger<PullRequestVerificationWorker>.Instance, auth, acceptance);
    }

    private PullRequestEvent Event(string headSha) => new("example/repo", _repo, 7, "main", headSha);

    private string Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "--quiet", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string Git(params string[] args)
    {
        var result = _git.RunAsync("git", [.. _identity, .. args], _repo, TimeSpan.FromMinutes(1)).GetAwaiter().GetResult();
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output;
    }

    /// <summary>Real git, fake build with a fixed exit code.</summary>
    private sealed class GitPlusFakeBuild(IProcessRunner git, int buildExit) : IProcessRunner
    {
        public List<(IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string>? Environment)> Calls { get; } = [];

        public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default)
        {
            Calls.Add((arguments, environment));
            return executable == "git"
                ? git.RunAsync(executable, arguments, workingDirectory, timeout, environment, ct)
                : Task.FromResult(new ProcessResult(buildExit, false, "fake build"));
        }
    }

    private sealed class RecordingSink : IAcceptanceVerdictSink
    {
        public List<VerifiedCheckRun> Calls { get; } = [];

        public bool Throw { get; init; }

        public Task<AcceptanceVerdictResult> RecordCheckRunAsync(VerifiedCheckRun run, CancellationToken ct = default)
        {
            Calls.Add(run);
            return Throw ? throw new InvalidOperationException("sink down") : Task.FromResult(new AcceptanceVerdictResult(1, 1));
        }
    }

    private sealed class FixedAuth(CloneCredentialResult result) : IVerificationCloneAuth
    {
        public ValueTask<CloneCredentialResult> AcquireAsync(string repoFullName, CancellationToken ct = default) => ValueTask.FromResult(result);
    }

    private sealed class MemoryCheckRunStore : ICheckRunStore
    {
        private readonly List<CheckRunRecord> _rows = [];

        public IReadOnlyList<CheckRunRecord> Rows
        {
            get
            {
                lock (_rows)
                {
                    return [.. _rows];
                }
            }
        }

        public ValueTask AppendAsync(CheckRunRecord record, CancellationToken cancellationToken)
        {
            lock (_rows)
            {
                _rows.Add(record);
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<CheckRunRecord?> GetAsync(Guid id, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Rows.FirstOrDefault(r => r.Id == id));

        public ValueTask<IReadOnlyList<CheckRunRecord>> ListByCommitAsync(string commit, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<CheckRunRecord>>([.. Rows.Where(r => r.Commit == commit)]);
    }

    private static class FlagCodesFor
    {
        public const string SkipAdded = Bazaar.Server.Coding.Checks.FlagCodes.SkipAdded;
        public const string TestFileChanged = Bazaar.Server.Coding.Checks.FlagCodes.TestFileChanged;
    }
}
