using Bazaar.Server.Security.Approvals;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoResponderTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly KodoCaller _owner = new(Guid.NewGuid(), "owner");

    private sealed class Store(FakeTimeProvider time) : IOwnerApprovalEnqueuer, IApprovalStore
    {
        public Dictionary<Guid, ApprovalRequest> Rows { get; } = [];

        private readonly Dictionary<string, Guid> _byKey = [];

        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default)
        {
            if (!_byKey.TryGetValue(request.ActionKey, out Guid id))
            {
                id = Guid.NewGuid();
                _byKey[request.ActionKey] = id;
                Rows[id] = new ApprovalRequest(id, request.AgentId, Guid.Empty, request.Tool, null, [], request.Summary, [], ApprovalStatus.Pending, time.GetUtcNow(), time.GetUtcNow().AddHours(24));
            }

            return Task.FromResult(id);
        }

        public Task InsertAsync(ApprovalRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.GetValueOrDefault(id));

        public Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default)
        {
            if (Rows[id].Status != expected)
            {
                return Task.FromResult(false);
            }

            Rows[id] = updated;
            return Task.FromResult(true);
        }

        public void Decide(ApprovalStatus status, bool signed = true) =>
            Rows[Rows.Keys.Single()] = Rows.Values.Single() with
            {
                Status = status,
                DecidedBy = "owner",
                DeviceId = "dev",
                DecidedAt = time.GetUtcNow(),
                Signature = signed ? [1, 2, 3] : null,
            };
    }

    private sealed class Runner(string control, KodoActionResult result) : IKodoActionRunner
    {
        public int Runs { get; private set; }

        public string Control => control;

        public ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken)
        {
            Runs++;
            return ValueTask.FromResult(result);
        }
    }

    private static (KodoResponder Responder, Store Store, Runner Runner) Build(KodoActionResult? result = null)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero));
        var store = new Store(time);
        var runner = new Runner("restart", result ?? KodoActionResult.Handed("ok"));
        return (new KodoResponder(store, store, [runner], time), store, runner);
    }

    private static KodoControlRequest Request(string control = "restart", string key = "key-0000001") => new(control, key, _owner);

    [Fact]
    public async Task First_request_files_an_approval_and_runs_nothing()
    {
        var (responder, store, runner) = Build();

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.True(outcome.Accepted);
        Assert.Equal("approval_pending", outcome.Code);
        Assert.Equal(0, runner.Runs);
        Assert.Equal("kodo.control.restart", Assert.Single(store.Rows.Values).Tool);
    }

    [Fact]
    public async Task A_resend_while_pending_makes_no_second_approval()
    {
        var (responder, store, runner) = Build();

        await responder.HandleAsync(Request(), _ct);
        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.Equal("approval_pending", outcome.Code);
        Assert.Single(store.Rows);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task A_signed_approval_runs_the_runner_once_and_a_repeat_runs_nothing()
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved);

        var first = await responder.HandleAsync(Request(), _ct);
        var again = await responder.HandleAsync(Request(), _ct);

        Assert.True(first.Accepted);
        Assert.Equal("started", first.Code);
        Assert.Equal("already_run", again.Code);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task An_approval_without_a_signature_refuses_and_runs_nothing()
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved, signed: false);

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.False(outcome.Accepted);
        Assert.Equal("approval_unsigned", outcome.Code);
        Assert.Equal(0, runner.Runs);
    }

    [Theory]
    [InlineData(ApprovalStatus.Denied, "approval_denied")]
    [InlineData(ApprovalStatus.Expired, "approval_expired")]
    public async Task A_denied_or_expired_approval_refuses(ApprovalStatus status, string code)
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(status);

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.False(outcome.Accepted);
        Assert.Equal(code, outcome.Code);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task A_different_key_is_a_different_approval()
    {
        var (responder, store, _) = Build();

        await responder.HandleAsync(Request(key: "key-0000001"), _ct);
        await responder.HandleAsync(Request(key: "key-0000002"), _ct);

        Assert.Equal(2, store.Rows.Count);
    }

    [Fact]
    public async Task A_control_with_no_runner_is_refused_before_any_approval_is_filed()
    {
        var (responder, store, _) = Build();

        var outcome = await responder.HandleAsync(Request("rollback"), _ct);

        Assert.Equal("no_runner", outcome.Code);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_runner_that_cannot_start_refuses_and_the_grant_is_spent()
    {
        var (responder, store, runner) = Build(KodoActionResult.Failed("sentinel_unreachable", "no"));
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved);

        var outcome = await responder.HandleAsync(Request(), _ct);
        var again = await responder.HandleAsync(Request(), _ct);

        Assert.Equal("sentinel_unreachable", outcome.Code);
        Assert.Equal("already_run", again.Code);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task Isolate_with_nothing_registered_says_so()
    {
        var result = await new IsolateRunner([]).RunAsync(new KodoActionRequest("isolate", "key-0000001", _owner), _ct);

        Assert.False(result.Started);
        Assert.Equal("nothing_to_isolate", result.Code);
    }

    [Fact]
    public async Task The_command_channel_writes_one_file_and_no_temp_file_is_left()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kodo-cmd-" + Guid.NewGuid().ToString("N"));
        try
        {
            var channel = new FileSentinelCommandChannel(dir, TimeProvider.System);

            Assert.True(channel.TrySend("restart", "key-0000001"));

            string folder = Path.Combine(dir, FileSentinelCommandChannel.FolderName);
            string file = Assert.Single(Directory.GetFiles(folder));
            Assert.EndsWith(".json", file, StringComparison.Ordinal);
            Assert.Contains("\"restart\"", await File.ReadAllTextAsync(file, _ct), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
