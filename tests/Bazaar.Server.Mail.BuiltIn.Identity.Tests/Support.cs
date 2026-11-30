using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.PrivacyAudit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Tests;

/// <summary>A credential store held in memory.</summary>
internal sealed class InMemoryCredentialStore : IMailboxCredentialStore
{
    private readonly ConcurrentDictionary<Guid, MailboxCredentialRecord> _rows = new();

    public int ListCalls;

    public IReadOnlyCollection<MailboxCredentialRecord> All => [.. _rows.Values];

    public Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct)
    {
        lock (_rows)
        {
            if (_rows.Values.Count(r => r.Mailbox == record.Mailbox && r.IsActive(now)) >= activeCap)
            {
                return Task.FromResult(false);
            }

            _rows[record.Id] = record;
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct)
    {
        Interlocked.Increment(ref ListCalls);
        return Task.FromResult<IReadOnlyList<MailboxCredentialRecord>>([.. _rows.Values.Where(r => r.Mailbox == mailbox && r.IsActive(now))]);
    }

    public Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct) =>
        Task.FromResult(_rows.TryGetValue(credentialId, out var row) ? row : null);

    public Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct)
    {
        lock (_rows)
        {
            if (!_rows.TryGetValue(credentialId, out var row) || row.RevokedAt is not null)
            {
                return Task.FromResult(false);
            }

            _rows[credentialId] = row with { RevokedAt = now };
            return Task.FromResult(true);
        }
    }
}

/// <summary>A secret store held in memory. It counts reads and writes so tests can see the key is created once.</summary>
internal sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, byte[]> _values = new();

    public int Puts;

    public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
    {
        Interlocked.Increment(ref Puts);
        _values[scope.Key + "/" + name.Value] = value.Bytes.ToArray();
        return Task.CompletedTask;
    }

    public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
        _values.TryGetValue(scope.Key + "/" + name.Value, out var bytes)
            ? Task.FromResult(new SecretValue(bytes))
            : Task.FromException<SecretValue>(new SecretNotFoundException("not found"));

    public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => Task.CompletedTask;

    public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>An audit sink that keeps every row and runs the audit payload guard on it, as the real writers do.</summary>
internal sealed class RecordingAudit : IIdentityAudit
{
    public List<(string Kind, string Payload)> Rows { get; } = [];

    public bool Fails { get; set; }

    public Task AppendAsync(string kind, string payloadJson, CancellationToken ct)
    {
        if (Fails)
        {
            throw new InvalidOperationException("audit down");
        }

        AuditPayloadGuard.Ensure((JsonObject)JsonNode.Parse(payloadJson)!);
        lock (Rows)
        {
            Rows.Add((kind, payloadJson));
        }

        return Task.CompletedTask;
    }
}

/// <summary>A logger that keeps every formatted line and exception text.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Lines)
        {
            Lines.Add(formatter(state, exception) + " " + exception);
        }
    }
}

/// <summary>An authenticator wired to in-memory fakes and a controllable clock.</summary>
internal sealed class Harness
{
    public static readonly MailboxRef Alice = new("bazaar.test", "alice");
    public static readonly MailboxRef Bob = new("bazaar.test", "bob");

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    public InMemoryCredentialStore Store { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public RecordingAudit Audit { get; } = new();

    public CapturingLogger<IdentityMailboxAuthenticator> Log { get; } = new();

    public MailboxCredentialOptions Options { get; } = new();

    public IdentityMailboxAuthenticator Auth => _auth ??= Build();

    private IdentityMailboxAuthenticator? _auth;

    public IdentityMailboxAuthenticator Build() =>
        IdentityMailboxAuthenticator.Create(Store, Secrets, Audit, Clock, Options, Log);

    public async Task<MailboxCredentialIssue> IssueAsync(MailboxRef mailbox, string label = "laptop", TimeSpan? lifetime = null) =>
        await Auth.IssueAsync(MailboxCredentialCaller.Owner, mailbox, label, lifetime, TestContext.Current.CancellationToken);

    public Task<MailboxAuthResult> LoginAsync(string user, string secret, string? remote = "203.0.113.7") =>
        Auth.VerifyAsync(new MailboxAuthAttempt(user, secret, remote is null ? null : IPAddress.Parse(remote)), TestContext.Current.CancellationToken);
}
