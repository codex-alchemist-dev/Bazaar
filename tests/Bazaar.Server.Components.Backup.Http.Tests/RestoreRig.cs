using System.Net.Http.Headers;
using System.Text;
using Bazaar.Contracts.Restore;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.Components.Backup.Restore;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Checkpoints;
using Bazaar.Server.Wire.Connection;
using Cdax.Kodo.Anchoring;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Components.Backup.Http.Tests;

/// <summary>One sealed bundle in an inbox directory for the class (PBKDF2 at the floor is slow, so tests share it).</summary>
public sealed class InboxFixture : IDisposable
{
    public const string Passphrase = "http restore test passphrase 7Q!x";
    public const string BundleName = "bundle.bzrb";

    private static readonly DateTimeOffset _start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public InboxFixture()
    {
        Inbox = Path.Combine(Path.GetTempPath(), "bazaar-restore-inbox-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(Inbox);
        var rows = new List<AuditRecord>();
        AuditRecord? head = null;
        for (var i = 1; i <= 6; i++)
        {
            head = AuditChain.Append(head, _start.AddSeconds(i), "agent", "turn.post", $"payload-{i}");
            rows.Add(head);
        }

        After = rows.Skip(3).ToList();
        var root = new MerkleTree(After.Select(r => r.Hash)).Root();
        Anchor = new AuditCheckpoint(1, 3, 3, rows[2].Hash, root, _start);
        var payload = new RecoveryBundlePayload(
            RecoveryBundlePayload.CurrentVersion,
            new Dictionary<string, string>(),
            [7, 7, 7],
            Anchor.ChainHeadHash,
            [new RecoveryBackupSetEntry("base-1", SetSha, 1024)],
            [],
            []);
        RecoveryBundleFile.Write(Path.Combine(Inbox, BundleName), payload, Passphrase, KdfOptions.Default);
    }

    public static string SetSha => new('a', 64);

    public string Inbox { get; }

    public AuditCheckpoint Anchor { get; }

    public List<AuditRecord> After { get; }

    public void Dispose() => Directory.Delete(Inbox, recursive: true);
}

/// <summary>Every port of the wizard in one fake, with gates to hold a restore in a state.</summary>
internal sealed class FakePorts : IRestoreTargetProbe, ILiveDataPreserver, IRestoreBackupSource, IRestoreKeyRestorer,
    IRestoreDatabaseRestorer, IRestoreFilesRestorer, IRestoreIndexRebuilder, IRestoreAuditEvidenceSource, IRestoreAuditSink,
    IRestoreWriteGate, IAuditCheckpointSigner, IRestoreReadOnlyStateStore, IHardwareKeyAssertionVerifier, IOwnerBiometricVerifier,
    IRestoreRecoveryCaseSource
{
    private static readonly DateTimeOffset _caseStart = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly InboxFixture _fixture;

    public FakePorts(InboxFixture fixture) => _fixture = fixture;

    public const string CaseId = "case-1";

    /// <summary>The database step waits on this when set, so the restore stays Running.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public bool DatabaseThrows { get; set; }

    public bool Populated { get; set; }

    public bool AssertionValid { get; set; } = true;

    public bool WritesEnabled { get; private set; }

    public List<RecoveryAuditEvent> Events { get; } = [];

    public byte[]? AssertionSeen { get; private set; }

    public byte[]? BiometricSeen { get; private set; }

    public string? ConfirmedBySeen { get; private set; }

    public RecoveryCase? Case { get; set; }

    /// <summary>A case taken through the real transitions to Completed.</summary>
    public static RecoveryCase CompletedCase()
    {
        var c = RecoveryCase.Initiate(CaseId, QuorumPolicy.Default, "m1", ["dev1"], ["m1", "m2", "m3"], _caseStart).Case;
        c = c.StartTimeLock(_caseStart).Case;
        c = c.AcceptAssertion("m1", new byte[] { 5, 5 }, new Accept(), _caseStart).Case;
        c = c.AcceptAssertion("m2", new byte[] { 5, 5 }, new Accept(), _caseStart).Case;
        return c.Complete(_caseStart + QuorumPolicy.Default.RecoveryTimeLock).Case;
    }

    public RestoreWizard Wizard(string id) =>
        new(this, this, this, this, this, this, this, this, this, this, this, this, this, this, restoreId: id);

    public Task<bool> IsPopulatedAsync(CancellationToken ct) => Task.FromResult(Populated);

    public Task PreserveAsync(string restoreId, CancellationToken ct) => Task.CompletedTask;

    public Task<(string Sha256Hex, long SizeBytes)?> DescribeAsync(string name, CancellationToken ct) =>
        Task.FromResult<(string, long)?>((InboxFixture.SetSha, 1024));

    public Task RestoreKeysAsync(ReadOnlyMemory<byte> kekExport, CancellationToken ct) => Task.CompletedTask;

    public async Task RestoreDatabaseAsync(IReadOnlyList<RecoveryBackupSetEntry> sets, DateTimeOffset? pointInTime, CancellationToken ct)
    {
        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(ct);
        }

        if (DatabaseThrows)
        {
            throw new IOException("secret-path /var/lib/very-secret " + InboxFixture.Passphrase);
        }
    }

    public Task RestoreSoulFoldersAsync(IReadOnlyList<RecoveryBackupSetEntry> sets, CancellationToken ct) => Task.CompletedTask;

    public Task RestoreVaultAsync(IReadOnlyList<RecoveryBackupSetEntry> sets, CancellationToken ct) => Task.CompletedTask;

    public Task RebuildAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<RestoreAuditEvidence?> LoadAsync(byte[] bundleHead, CancellationToken ct) =>
        Task.FromResult<RestoreAuditEvidence?>(new RestoreAuditEvidence(_fixture.Anchor, [1, 2, 3, 4], _fixture.After));

    public Task AppendAsync(RecoveryAuditEvent auditEvent, CancellationToken ct)
    {
        lock (Events)
        {
            Events.Add(auditEvent);
        }

        return Task.CompletedTask;
    }

    public Task EnterReadOnlyAsync(string restoreId, CancellationToken ct) => Task.CompletedTask;

    public Task EnableWritesAsync(string restoreId, CancellationToken ct)
    {
        WritesEnabled = true;
        return Task.CompletedTask;
    }

    public Task PersistAsync(string restoreId, CancellationToken ct) => Task.CompletedTask;

    public Task ClearAsync(string restoreId, CancellationToken ct) => Task.CompletedTask;

    public bool Verify(string caseId, string memberId, ReadOnlyMemory<byte> assertion)
    {
        AssertionSeen = assertion.ToArray();
        ConfirmedBySeen = memberId;
        return AssertionValid;
    }

    public bool Verify(string ownerId, ReadOnlyMemory<byte> assertion)
    {
        BiometricSeen = assertion.ToArray();
        return true;
    }

    public Task<RecoveryCase?> FindAsync(string caseId, CancellationToken ct) => Task.FromResult(Case);

    string IAuditCheckpointSigner.KeyId => "test-key";

    byte[] IAuditCheckpointSigner.Sign(ReadOnlyMemory<byte> data) => [1, 2, 3, 4];

    bool IAuditCheckpointSigner.Verify(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature) =>
        signature.Span.SequenceEqual(new byte[] { 1, 2, 3, 4 });

    private sealed class Accept : IHardwareKeyAssertionVerifier
    {
        public bool Verify(string caseId, string memberId, ReadOnlyMemory<byte> assertion) => true;
    }
}

internal sealed class FakeFactory(Func<string, RestoreWizard> create) : IRestoreWizardFactory
{
    public int Created { get; private set; }

    public RestoreWizard Create(string restoreId)
    {
        Created++;
        return create(restoreId);
    }
}

internal sealed class FakeAuth : IConnectionAuthenticator
{
    public Dictionary<string, AuthResult> Tokens { get; } = [];

    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(credential is not null && Tokens.TryGetValue(credential.Value, out var r) ? r : AuthResult.Fail("no"));
}

/// <summary>Collects every log line with its exception text, to prove nothing secret is logged.</summary>
internal sealed class CaptureLogs : ILoggerProvider
{
    private readonly List<string> _lines = [];

    public string All
    {
        get
        {
            lock (_lines)
            {
                return string.Join('\n', _lines);
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Capture(this);

    public void Dispose()
    {
    }

    private sealed class Capture(CaptureLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner._lines)
            {
                owner._lines.Add(formatter(state, exception) + (exception is null ? string.Empty : "\n" + exception));
            }
        }
    }
}

/// <summary>An in-process server with the restore routes over a fake wizard.</summary>
internal sealed class RestoreRig : IAsyncDisposable
{
    public static readonly Guid Owner = Guid.Parse("0197a000-0000-7000-8000-000000000001");
    public static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly InboxFixture _inbox;
    private WebApplication? _app;

    public RestoreRig(InboxFixture inbox)
    {
        _inbox = inbox;
        Ports = new FakePorts(inbox) { Case = FakePorts.CompletedCase() };
        Factory = new FakeFactory(id => CreateOverride?.Invoke(id) ?? Ports.Wizard(id));
        Auth.Tokens["owner"] = AuthResult.Success(new PrincipalRef(Owner, "owner"));
        Auth.Tokens["coworker"] = AuthResult.Success(new PrincipalRef(Owner, "human"));
        Auth.Tokens["agent"] = AuthResult.Success(new PrincipalRef(Owner, "agent"));
        Auth.Tokens["expired"] = AuthResult.Success(new PrincipalRef(Owner, "owner"), null, Now.AddMinutes(-1));
    }

    public FakePorts Ports { get; }

    public Func<string, RestoreWizard>? CreateOverride { get; set; }

    public FakeFactory Factory { get; }

    public FakeAuth Auth { get; } = new();

    public FakeTimeProvider Time { get; } = new(Now);

    public CaptureLogs Logs { get; } = new();

    public RestoreRouteOptions Options { get; } = new() { FinishedRetention = TimeSpan.FromMinutes(10), MaxEntries = 4 };

    public bool RegisterFactory { get; set; } = true;

    public bool RegisterCaseSource { get; set; } = true;

    public HttpClient Client { get; private set; } = null!;

    public HttpMessageHandler Handler { get; private set; } = null!;

    public async Task StartAsync(bool inbox = true)
    {
        Options.InboxDirectory = inbox ? _inbox.Inbox : null;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(Logs);
        builder.Services.AddRouting();
        builder.Services.AddOptions<WireOptions>();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<IConnectionAuthenticator>(Auth);
        builder.Services.AddSingleton(Options);
        builder.Services.AddSingleton(new RestoreSessionRegistry(Time, Options));
        if (RegisterFactory)
        {
            builder.Services.AddSingleton<IRestoreWizardFactory>(Factory);
        }

        if (RegisterCaseSource)
        {
            builder.Services.AddSingleton<IRestoreRecoveryCaseSource>(Ports);
        }

        _app = builder.Build();
        _app.MapBazaarRestoreRoutes();
        await _app.StartAsync(TestContext.Current.CancellationToken);
        Client = _app.GetTestClient();
        Handler = _app.GetTestServer().CreateHandler();
    }

    public async ValueTask DisposeAsync()
    {
        Ports.Hold?.TrySetResult();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, string? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static string StartJson(string bundle = InboxFixture.BundleName, string? restoreId = null, string? overwrite = null, string caseId = FakePorts.CaseId) =>
        System.Text.Json.JsonSerializer.Serialize(
            new RestoreStartDto(bundle, InboxFixture.Passphrase, caseId, restoreId, null, overwrite),
            RestoreContractsJsonContext.Default.RestoreStartDto);

    public static string ConfirmJson(string restoreId, byte[]? assertion = null, byte[]? biometric = null) =>
        System.Text.Json.JsonSerializer.Serialize(
            new RestoreConfirmWritesDto(restoreId, Convert.ToBase64String(assertion ?? [5, 5]), Convert.ToBase64String(biometric ?? [6, 6])),
            RestoreContractsJsonContext.Default.RestoreConfirmWritesDto);

    public async Task<RestoreStatusDto> StatusAsync(string restoreId)
    {
        using var response = await SendAsync(HttpMethod.Get, RestoreRoutes.Status(restoreId), "owner");
        response.EnsureSuccessStatusCode();
        return (await System.Text.Json.JsonSerializer.DeserializeAsync(
            await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
            RestoreContractsJsonContext.Default.RestoreStatusDto,
            TestContext.Current.CancellationToken))!;
    }

    /// <summary>Polls the status route until <paramref name="state"/> shows, or fails after a timeout.</summary>
    public async Task<RestoreStatusDto> WaitForAsync(string restoreId, string state)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        RestoreStatusDto last;
        do
        {
            last = await StatusAsync(restoreId);
            if (last.State == state)
            {
                return last;
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        while (DateTime.UtcNow < deadline);

        throw new Xunit.Sdk.XunitException($"State {state} was not reached; last was {last.State}.");
    }
}
